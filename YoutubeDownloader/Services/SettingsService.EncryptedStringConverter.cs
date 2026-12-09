using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YoutubeDownloader.Utils.Extensions;

namespace YoutubeDownloader.Services;

public partial class SettingsService
{
    // Encrypts secrets (OAuth tokens, client secret) with a key derived from the machine ID,
    // so a copied settings file is useless on another computer.
    private class EncryptedStringConverter : JsonConverter<string?>
    {
        private static readonly Lazy<byte[]> Key = new(() =>
            Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(Environment.TryGetMachineId() ?? string.Empty),
                Encoding.UTF8.GetBytes(ThisAssembly.Project.EncryptionSalt),
                600_000,
                HashAlgorithmName.SHA256,
                16
            )
        );

        public override string? Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        )
        {
            if (reader.TokenType != JsonTokenType.String)
                return null;

            var value = reader.GetString();
            if (string.IsNullOrWhiteSpace(value))
                return null;

            try
            {
                var encryptedData = Convert.FromHexString(value);
                var data = new byte[encryptedData.AsSpan(28).Length];

                // Layout: nonce (12 bytes) | tag (16 bytes) | cipher
                using var aes = new AesGcm(Key.Value, 16);
                aes.Decrypt(
                    encryptedData.AsSpan(0, 12),
                    encryptedData.AsSpan(28),
                    encryptedData.AsSpan(12, 16),
                    data
                );

                return Encoding.UTF8.GetString(data);
            }
            catch (Exception ex)
                when (ex is FormatException or CryptographicException or ArgumentException)
            {
                return null;
            }
        }

        public override void Write(
            Utf8JsonWriter writer,
            string? value,
            JsonSerializerOptions options
        )
        {
            if (string.IsNullOrEmpty(value))
            {
                writer.WriteNullValue();
                return;
            }

            var data = Encoding.UTF8.GetBytes(value);
            var encryptedData = new byte[28 + data.Length];

            RandomNumberGenerator.Fill(encryptedData.AsSpan(0, 12));

            using var aes = new AesGcm(Key.Value, 16);
            aes.Encrypt(
                encryptedData.AsSpan(0, 12),
                data,
                encryptedData.AsSpan(28),
                encryptedData.AsSpan(12, 16)
            );

            writer.WriteStringValue(Convert.ToHexStringLower(encryptedData));
        }
    }
}
