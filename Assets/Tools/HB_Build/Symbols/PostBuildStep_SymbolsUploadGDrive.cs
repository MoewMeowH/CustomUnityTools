using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;

namespace HB.CustomBuild.Editor
{
    /// <summary>
    /// 모은 심볼 폴더를 Google Drive(공유 드라이브) 폴더 CustomEntries[HB.Symbols.GDriveFolderId] 아래에 올린다.
    /// 서비스 계정 JSON 키 경로는 환경 변수 HB_GDRIVE_SA_KEY. 실패해도 빌드를 멈추지 않고 경고로 남긴다 (Jenkins UNSTABLE).
    /// </summary>
    public class PostBuildStep_SymbolsUploadGDrive : IPostBuildStep
    {
        // 클래스 이름이 바뀌어도 프로필의 비활성 목록이 깨지지 않도록 ID를 고정한다 (파생 클래스도 같은 ID를 이어받음)
        public virtual string StepId => "HB.CustomBuild.Editor.PostBuildStep_SymbolsUploadGDrive";
        public virtual int ExecutionOrder => 130;
        public virtual string StepName => "Android 크래시 심볼 Google Drive 업로드 (HB.Symbols.GDriveFolderId)";

        public virtual bool IsActive(BuildContext context) =>
            context.Target == BuildTarget.Android && !string.IsNullOrWhiteSpace(context.GetCustomData<string>(SymbolsKeys.GDRIVE_FOLDER_ID));

        public virtual void OnPostBuild(BuildContext context)
        {
            string folder = context.GetCustomData<string>(SymbolsKeys.FOLDER);
            if (folder == null)
            {
                BuildHelper.Log("[Symbols] No collected symbols. Skipping Google Drive upload.");
                return;
            }

            string parentId = context.GetCustomData<string>(SymbolsKeys.GDRIVE_FOLDER_ID).Trim();
            try
            {
                string keyPath = Environment.GetEnvironmentVariable(SymbolsKeys.GDRIVE_KEY_ENV);
                if (string.IsNullOrWhiteSpace(keyPath))
                    throw new InvalidOperationException($"Environment variable {SymbolsKeys.GDRIVE_KEY_ENV} (service account JSON key path) is not set.");
                var key = ServiceAccountJwt.ParseKey(File.ReadAllText(keyPath.Trim().Trim('"')));

                BuildHelper.Log($"[Symbols] Uploading {folder} to Google Drive folder {parentId} as {key.client_email}");
                // 빌드는 메인 스레드에서 기다린다. 이어지는 작업이 메인 스레드 SynchronizationContext를 기다리지 않게 스레드 풀에서 돌린다
                string folderId = Task.Run(async () =>
                {
                    using var client = new GDriveClient(GDriveClient.CreateDefaultHandler(), BuildHelper.Log);
                    await client.AuthorizeAsync(key, DateTime.UtcNow).ConfigureAwait(false);
                    return await client.UploadFolderAsync(folder, parentId).ConfigureAwait(false);
                }).GetAwaiter().GetResult();
                BuildHelper.Log($"[Symbols] Google Drive upload done (folder id {folderId}).");
            }
            catch (Exception ex)
            {
                context.AddWarning($"[Symbols] Google Drive upload failed. The build output is fine; upload '{folder}' by hand. {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
