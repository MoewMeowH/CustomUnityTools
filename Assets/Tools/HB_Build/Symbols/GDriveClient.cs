using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 심볼 업로드에 필요한 Drive API v3만 부른다: 서비스 계정 토큰 · 폴더 만들기 · resumable 업로드 (공유 드라이브, supportsAllDrives).
    /// 외부 DLL 없이 HttpClient로 직접 부른다. 시험은 HttpMessageHandler를 바꿔 끼운다.
    /// </summary>
    internal sealed class GDriveClient : IDisposable
    {
        private const string FILES_URL = "https://www.googleapis.com/drive/v3/files?supportsAllDrives=true&fields=id";
        private const string UPLOAD_URL = "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&supportsAllDrives=true&fields=id";
        private const string FOLDER_MIME = "application/vnd.google-apps.folder";
        private const int RESUME_INCOMPLETE = 308;

        /// <summary> 조각 크기 (256 KB의 배수여야 한다) </summary>
        internal int ChunkSize = 8 * 1024 * 1024;
        /// <summary> 조각 하나가 5xx · 429 · 연결 오류로 실패했을 때 다시 해 보는 횟수 </summary>
        internal int MaxRetries = 5;
        /// <summary> n번째 재시도 전 대기 (시험은 0으로 바꾼다) </summary>
        internal Func<int, TimeSpan> Backoff = attempt => TimeSpan.FromSeconds(Math.Min(32, 1 << attempt));

        private readonly HttpClient m_Http;
        private readonly Action<string> m_Log;
        private string m_AccessToken;

        [Serializable] private class TokenResponse { public string access_token; }
        [Serializable] private class IdResponse { public string id; }
        // JsonUtility는 null 문자열도 ""로 쓰므로 파일과 폴더 메타데이터를 나눈다 (파일에 mimeType ""이 가지 않게)
        [Serializable] private class FileMetadata { public string name; public string[] parents; }
        [Serializable] private class FolderMetadata { public string name; public string mimeType; public string[] parents; }

        public GDriveClient(HttpMessageHandler handler, Action<string> log)
        {
            m_Http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
            m_Log = log ?? (_ => { });
        }

        /// <summary> 308(Resume Incomplete)을 리다이렉트로 따라가지 않는 기본 핸들러 </summary>
        public static HttpMessageHandler CreateDefaultHandler() => new HttpClientHandler { AllowAutoRedirect = false };

        public void Dispose() => m_Http.Dispose();

        public async Task AuthorizeAsync(ServiceAccountKey key, DateTime nowUtc)
        {
            string assertion = ServiceAccountJwt.CreateAssertion(key, ServiceAccountJwt.DRIVE_SCOPE, nowUtc);
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion,
            });
            using var response = await m_Http.PostAsync(key.token_uri, form).ConfigureAwait(false);
            string body = await ReadBody(response).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Token request failed: {(int)response.StatusCode} {body}");
            m_AccessToken = JsonUtility.FromJson<TokenResponse>(body)?.access_token;
            if (string.IsNullOrEmpty(m_AccessToken))
                throw new InvalidOperationException("Token response has no access_token.");
        }

        /// <summary> parentId 아래에 folder 이름의 폴더를 만들고 파일을 올린다. manifest.json은 마지막에 올린다. 만든 폴더 ID </summary>
        public async Task<string> UploadFolderAsync(string folder, string parentId)
        {
            string folderId = await CreateFolderAsync(Path.GetFileName(folder), parentId).ConfigureAwait(false);
            var files = Directory.GetFiles(folder)
                .OrderBy(f => Path.GetFileName(f) == SymbolsKeys.MANIFEST_FILE ? 1 : 0)
                .ThenBy(f => f, StringComparer.Ordinal);
            foreach (string file in files)
                await UploadFileAsync(file, folderId).ConfigureAwait(false);
            return folderId;
        }

        public async Task<string> CreateFolderAsync(string name, string parentId)
        {
            var metadata = new FolderMetadata { name = name, mimeType = FOLDER_MIME, parents = new[] { parentId } };
            using var request = NewRequest(HttpMethod.Post, FILES_URL);
            request.Content = new StringContent(JsonUtility.ToJson(metadata), Encoding.UTF8, "application/json");
            using var response = await m_Http.SendAsync(request).ConfigureAwait(false);
            string body = await ReadBody(response).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Creating Drive folder '{name}' failed: {(int)response.StatusCode} {body}");
            return JsonUtility.FromJson<IdResponse>(body).id;
        }

        /// <summary> resumable 업로드. 조각이 실패하면 대기 뒤 받은 위치를 물어 이어 올린다. 올린 파일 ID </summary>
        public async Task<string> UploadFileAsync(string path, string parentId)
        {
            long total = new FileInfo(path).Length;
            string name = Path.GetFileName(path);
            string session = await StartSessionAsync(name, parentId, total).ConfigureAwait(false);

            using var file = File.OpenRead(path);
            var buffer = new byte[ChunkSize];
            long offset = 0;
            int failures = 0;
            while (true)
            {
                UploadState state;
                try
                {
                    if (total == 0)
                    {
                        // 빈 파일은 본문 없이 "bytes */0"으로 끝낸다
                        state = await PutAsync(session, new ByteArrayContent(Array.Empty<byte>()), new ContentRangeHeaderValue(0)).ConfigureAwait(false);
                    }
                    else
                    {
                        int length = (int)Math.Min(ChunkSize, total - offset);
                        file.Position = offset;
                        ReadExactly(file, buffer, length);
                        state = await PutAsync(session, new ByteArrayContent(buffer, 0, length), new ContentRangeHeaderValue(offset, offset + length - 1, total)).ConfigureAwait(false);
                    }
                    // 308인데 받은 위치가 그대로면 같은 조각을 끝없이 보내지 않도록 실패로 센다
                    if (state.Retry || (state.FileId == null && state.NextOffset <= offset))
                        state = await RecoverAsync(session, total, ++failures).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
                {
                    m_Log($"[Symbols] Upload of {name} interrupted ({ex.Message}).");
                    state = await RecoverAsync(session, total, ++failures).ConfigureAwait(false);
                }

                if (state.FileId != null)
                {
                    m_Log($"[Symbols] Uploaded {name} ({total / (1024d * 1024d):F1} MB)");
                    return state.FileId;
                }
                if (state.NextOffset > offset)
                    failures = 0;
                offset = state.NextOffset;
                if (total > 0)
                    m_Log($"[Symbols] {name}: {offset * 100 / total}%");
            }
        }

        private struct UploadState
        {
            public string FileId;   // 다 올라감
            public long NextOffset; // 308: 다음에 보낼 위치
            public bool Retry;      // 5xx · 429
        }

        private async Task<string> StartSessionAsync(string name, string parentId, long total)
        {
            var metadata = new FileMetadata { name = name, parents = new[] { parentId } };
            using var request = NewRequest(HttpMethod.Post, UPLOAD_URL);
            request.Headers.Add("X-Upload-Content-Type", "application/octet-stream");
            request.Headers.Add("X-Upload-Content-Length", total.ToString());
            request.Content = new StringContent(JsonUtility.ToJson(metadata), Encoding.UTF8, "application/json");
            using var response = await m_Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Headers.Location == null)
                throw new InvalidOperationException($"Starting upload of '{name}' failed: {(int)response.StatusCode} {await ReadBody(response).ConfigureAwait(false)}");
            return response.Headers.Location.ToString();
        }

        /// <summary> 실패한 뒤 대기하고 서버가 받은 위치를 묻는다 ("bytes */total"). 다시 실패하면 횟수 안에서 되풀이 </summary>
        private async Task<UploadState> RecoverAsync(string session, long total, int failures)
        {
            while (true)
            {
                if (failures > MaxRetries)
                    throw new InvalidOperationException($"Upload failed after {MaxRetries} retries.");
                await Task.Delay(Backoff(failures)).ConfigureAwait(false);
                try
                {
                    var state = await PutAsync(session, new ByteArrayContent(Array.Empty<byte>()), new ContentRangeHeaderValue(total)).ConfigureAwait(false);
                    if (!state.Retry)
                        return state;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
                {
                    m_Log($"[Symbols] Upload status query failed ({ex.Message}).");
                }
                failures++;
            }
        }

        private async Task<UploadState> PutAsync(string session, HttpContent content, ContentRangeHeaderValue range)
        {
            using var request = NewRequest(HttpMethod.Put, session);
            request.Content = content;
            content.Headers.ContentRange = range;
            using var response = await m_Http.SendAsync(request).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status == 200 || status == 201)
                return new UploadState { FileId = JsonUtility.FromJson<IdResponse>(await ReadBody(response).ConfigureAwait(false)).id };
            if (status == RESUME_INCOMPLETE)
                return new UploadState { NextOffset = ParseRangeEnd(response) };
            if (status >= 500 || status == 429)
                return new UploadState { Retry = true };
            throw new InvalidOperationException($"Upload failed: {status} {await ReadBody(response).ConfigureAwait(false)}");
        }

        /// <summary> 308의 "Range: bytes=0-N" → N + 1. Range가 없으면 아무것도 받지 않은 것 (0) </summary>
        internal static long ParseRangeEnd(HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Range", out var values))
                return 0;
            string value = values.FirstOrDefault() ?? string.Empty;
            int dash = value.LastIndexOf('-');
            return dash >= 0 && long.TryParse(value.Substring(dash + 1), out long end) ? end + 1 : 0;
        }

        private HttpRequestMessage NewRequest(HttpMethod method, string url)
        {
            if (m_AccessToken == null)
                throw new InvalidOperationException("Call AuthorizeAsync first.");
            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_AccessToken);
            return request;
        }

        private static async Task<string> ReadBody(HttpResponseMessage response) =>
            response.Content == null ? string.Empty : await response.Content.ReadAsStringAsync().ConfigureAwait(false);

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n == 0) throw new EndOfStreamException("File became shorter during upload.");
                read += n;
            }
        }
    }
}
