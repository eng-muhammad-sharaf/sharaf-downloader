using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SharafDownloader
{
    /// <summary>
    /// Encrypts and decrypts secrets using Windows DPAPI scoped to the current user.
    /// Reads legacy Masar dpapi: entries seamlessly while protecting new entries with dpapi2:.
    /// Plaintext secrets are never stored in state.json.
    /// </summary>
    public static class SecretStore
    {
        private static readonly byte[] EntropyV3 = Encoding.UTF8.GetBytes("SharafDownloader.SecretStore.v3.DPAPI");
        private static readonly byte[] LegacyEntropyV2 = Encoding.UTF8.GetBytes("Masar.SecretStore.v2.DPAPI");

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return null;
            byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
            byte[] cipherBytes = ProtectedData.Protect(plainBytes, EntropyV3, DataProtectionScope.CurrentUser);
            return "dpapi2:" + Convert.ToBase64String(cipherBytes);
        }

        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";

            byte[] entropy = null;
            string b64 = null;
            if (protectedText.StartsWith("dpapi2:", StringComparison.Ordinal))
            {
                entropy = EntropyV3;
                b64 = protectedText.Substring(7);
            }
            else if (protectedText.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                // Seamless backward compatibility with migrated Masar state.json
                entropy = LegacyEntropyV2;
                b64 = protectedText.Substring(6);
            }
            else
            {
                return "";
            }

            try
            {
                byte[] cipherBytes = Convert.FromBase64String(b64);
                byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return "";
            }
        }

        public static string GenerateRandomTokenHex(int byteLength)
        {
            byte[] data = new byte[Math.Max(16, byteLength)];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(data);
            }
            StringBuilder sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++)
                sb.Append(data[i].ToString("x2"));
            return sb.ToString();
        }

        public static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            if (ba.Length != bb.Length) return false;
            int diff = 0;
            for (int i = 0; i < ba.Length; i++)
                diff |= (ba[i] ^ bb[i]);
            return diff == 0;
        }

        public static bool IsSensitiveHeaderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim().ToLowerInvariant();
            return n == "authorization" ||
                   n == "proxy-authorization" ||
                   n == "cookie" ||
                   n == "x-api-key" ||
                   n == "x-auth-token" ||
                   n.Contains("token") ||
                   n.Contains("secret") ||
                   n.Contains("password") ||
                   n.Contains("key");
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string NormalizeSha256(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            return input.Trim().Replace(" ", "").Replace("-", "").ToLowerInvariant();
        }

        public static bool IsValidSha256Hex(string input)
        {
            string s = NormalizeSha256(input);
            if (s.Length != 64) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }
    }
}
