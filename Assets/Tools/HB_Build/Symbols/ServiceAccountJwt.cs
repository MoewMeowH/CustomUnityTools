using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace HB.CustomBuild.Editor
{
    /// <summary> Google 서비스 계정 JSON 키에서 쓰는 칸 (JsonUtility) </summary>
    [Serializable]
    internal class ServiceAccountKey
    {
        public string type;
        public string client_email;
        public string private_key;
        public string token_uri;
    }

    /// <summary>
    /// 서비스 계정 키로 OAuth 토큰 요청용 JWT(RS256)를 만든다.
    /// 6000.3 Mono는 RSA.ImportPkcs8PrivateKey가 PlatformNotSupportedException이라, PKCS#8 DER을 직접 읽어 ImportParameters로 넣는다.
    /// </summary>
    internal static class ServiceAccountJwt
    {
        public const string DRIVE_SCOPE = "https://www.googleapis.com/auth/drive";
        private const string DEFAULT_TOKEN_URI = "https://oauth2.googleapis.com/token";

        [Serializable]
        private class Header
        {
            public string alg = "RS256";
            public string typ = "JWT";
        }

        [Serializable]
        private class Claims
        {
            public string iss;
            public string scope;
            public string aud;
            public long iat;
            public long exp;
        }

        public static ServiceAccountKey ParseKey(string json)
        {
            ServiceAccountKey key;
            try
            {
                key = JsonUtility.FromJson<ServiceAccountKey>(json);
            }
            catch (ArgumentException ex)
            {
                throw new FormatException($"Service account key is not valid JSON: {ex.Message}");
            }
            if (key == null || key.type != "service_account" || string.IsNullOrEmpty(key.client_email) || string.IsNullOrEmpty(key.private_key))
                throw new FormatException("Not a service account key (need type \"service_account\", client_email, private_key).");
            if (string.IsNullOrEmpty(key.token_uri))
                key.token_uri = DEFAULT_TOKEN_URI;
            return key;
        }

        public static string CreateAssertion(ServiceAccountKey key, string scope, DateTime nowUtc)
        {
            long iat = new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds();
            var claims = new Claims { iss = key.client_email, scope = scope, aud = key.token_uri, iat = iat, exp = iat + 3600 };
            string signingInput = Base64Url(Encoding.UTF8.GetBytes(JsonUtility.ToJson(new Header()))) + "." +
                                  Base64Url(Encoding.UTF8.GetBytes(JsonUtility.ToJson(claims)));
            using RSA rsa = ImportPkcs8Pem(key.private_key);
            byte[] signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return signingInput + "." + Base64Url(signature);
        }

        internal static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary> "-----BEGIN PRIVATE KEY-----" PEM (PKCS#8, RSA) </summary>
        internal static RSA ImportPkcs8Pem(string pem)
        {
            const string begin = "-----BEGIN PRIVATE KEY-----", end = "-----END PRIVATE KEY-----";
            int start = pem.IndexOf(begin, StringComparison.Ordinal);
            int stop = pem.IndexOf(end, StringComparison.Ordinal);
            if (start < 0 || stop < start)
                throw new FormatException("private_key is not a PKCS#8 PEM (-----BEGIN PRIVATE KEY-----).");
            string body = pem.Substring(start + begin.Length, stop - start - begin.Length);
            var der = new DerReader(Convert.FromBase64String(body.Replace("\r", "").Replace("\n", "").Trim()));

            // PrivateKeyInfo ::= SEQUENCE { version, AlgorithmIdentifier, OCTET STRING { RSAPrivateKey } }
            der.Enter(0x30);
            der.ReadInteger();
            der.Skip(0x30);
            der.Enter(0x04);
            // RSAPrivateKey ::= SEQUENCE { version, n, e, d, p, q, dp, dq, qinv }
            der.Enter(0x30);
            der.ReadInteger();
            byte[] n = der.ReadInteger(), e = der.ReadInteger(), d = der.ReadInteger();
            byte[] p = der.ReadInteger(), q = der.ReadInteger(), dp = der.ReadInteger(), dq = der.ReadInteger(), qinv = der.ReadInteger();

            // ImportParameters는 D를 모듈러스 길이로, 나머지를 그 절반 길이로 맞춰야 받는다
            int half = (n.Length + 1) / 2;
            var parameters = new RSAParameters
            {
                Modulus = n, Exponent = e, D = PadLeft(d, n.Length),
                P = PadLeft(p, half), Q = PadLeft(q, half), DP = PadLeft(dp, half), DQ = PadLeft(dq, half), InverseQ = PadLeft(qinv, half),
            };
            var rsa = RSA.Create();
            rsa.ImportParameters(parameters);
            return rsa;
        }

        private static byte[] PadLeft(byte[] value, int size)
        {
            if (value.Length >= size) return value;
            var padded = new byte[size];
            Buffer.BlockCopy(value, 0, padded, size - value.Length, value.Length);
            return padded;
        }

        /// <summary> 위 구조만 읽는 최소 DER 읽기 (길이 넘침은 FormatException) </summary>
        private sealed class DerReader
        {
            private readonly byte[] m_Data;
            private int m_Pos;

            public DerReader(byte[] data) => m_Data = data;

            /// <summary> 태그를 확인하고 내용 첫 바이트로 들어간다 (SEQUENCE · OCTET STRING) </summary>
            public void Enter(byte tag) => ReadHeader(tag);

            public void Skip(byte tag)
            {
                // m_Pos += ReadHeader(tag)로 쓰면 ReadHeader가 옮기기 전의 m_Pos에 더해진다
                int length = ReadHeader(tag);
                m_Pos += length;
            }

            /// <summary> 부호용 앞 0을 뗀 큰 정수 (빅 엔디언) </summary>
            public byte[] ReadInteger()
            {
                int length = ReadHeader(0x02);
                int start = m_Pos, count = length;
                while (count > 1 && m_Data[start] == 0) { start++; count--; }
                var value = new byte[count];
                Buffer.BlockCopy(m_Data, start, value, 0, count);
                m_Pos += length;
                return value;
            }

            private int ReadHeader(byte tag)
            {
                if (m_Pos >= m_Data.Length || m_Data[m_Pos] != tag)
                    throw new FormatException($"Unexpected DER tag at {m_Pos} (expected 0x{tag:x2}).");
                m_Pos++;
                int length = m_Data[m_Pos++];
                if (length >= 0x80)
                {
                    int bytes = length & 0x7f;
                    if (bytes == 0 || bytes > 4) throw new FormatException("Unsupported DER length.");
                    length = 0;
                    for (int i = 0; i < bytes; i++)
                        length = (length << 8) | m_Data[m_Pos++];
                }
                if (length < 0 || m_Pos + length > m_Data.Length)
                    throw new FormatException("DER length is out of range.");
                return length;
            }
        }
    }
}
