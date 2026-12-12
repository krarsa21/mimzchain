using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MimzChainWeb
{
    // Secret material that must never appear in plain files, logs or the ledger.
    public class SecretsDto
    {
        public string FounderSeed { get; set; } = "";
        public string ValidatorPriv { get; set; } = "";
        public string VaultPriv { get; set; } = "";
        public string EscrowPriv { get; set; } = "";
    }

    // Encrypted-at-rest store: PBKDF2-SHA256 -> AES-256-GCM.
    // File layout: magic(4) | salt(16) | nonce(12) | tag(16) | ciphertext
    public static class SecretStore
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MZS1");
        private const int Iterations = 600_000;
        private const int HeaderLen = 4 + 16 + 12 + 16;

        public static void Save(string path, string passphrase, SecretsDto secrets)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] key = Derive(passphrase, salt);
            byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(secrets));
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(nonce, plain, cipher, tag);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(key);
            }

            byte[] file = new byte[HeaderLen + cipher.Length];
            Magic.CopyTo(file, 0);
            salt.CopyTo(file, 4);
            nonce.CopyTo(file, 20);
            tag.CopyTo(file, 32);
            cipher.CopyTo(file, HeaderLen);

            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, file);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, path, overwrite: true);
        }

        public static SecretsDto Load(string path, string passphrase)
        {
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < HeaderLen || !file.AsSpan(0, 4).SequenceEqual(Magic))
                throw new InvalidDataException("Secrets file has an unknown format.");

            byte[] salt = file[4..20];
            byte[] nonce = file[20..32];
            byte[] tag = file[32..48];
            byte[] cipher = file[HeaderLen..];
            byte[] key = Derive(passphrase, salt);
            byte[] plain = new byte[cipher.Length];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                var dto = JsonSerializer.Deserialize<SecretsDto>(Encoding.UTF8.GetString(plain));
                return dto ?? throw new InvalidDataException("Secrets file is empty.");
            }
            catch (CryptographicException)
            {
                throw new InvalidDataException("Wrong passphrase or tampered secrets file.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(key);
            }
        }

        private static byte[] Derive(string passphrase, byte[] salt) =>
            Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }

    public static class FileIO
    {
        // Write to a temp file, then rename, so a crash never leaves a half-written ledger.
        public static void AtomicWrite(string path, string content)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content, Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
    }

    public static class Validation
    {
        // Addresses are "MIMZ" + 36 lowercase hex characters (see MimzWallet.DeriveAddress).
        private static readonly Regex AddressPattern =
            new("^MIMZ[0-9a-f]{36}$", RegexOptions.CultureInvariant);

        public static bool IsAddress(string? s) => s != null && AddressPattern.IsMatch(s);

        public static string RequireEnv(string name, int minLength)
        {
            string? v = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(v) || v.Trim().Length < minLength)
                throw new InvalidOperationException($"Environment variable {name} is missing or shorter than {minLength} characters.");
            return v.Trim();
        }
    }
}
