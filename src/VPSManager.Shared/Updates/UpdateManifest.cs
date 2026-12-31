using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace VPSManager.Updates;

/// <summary>Nội dung update.json: bản mới nhất là gì và làm sao biết file tải về là thật.</summary>
public sealed class UpdateManifest
{
    public string Version { get; set; } = string.Empty;
    /// <summary>Tên file zip trong release "app" trên GitHub.</summary>
    public string File { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Notes { get; set; } = string.Empty;
    public string Signature { get; set; } = string.Empty;

    // Chữ ký bao trùm mọi trường, nên sửa bất kỳ trường nào cũng làm chữ ký hết hợp lệ
    private byte[] SignedContent()
        => Encoding.UTF8.GetBytes($"CloudSun update v1\n{Version}\n{File}\n{Sha256}\n{Size}\n{Notes}");

    public void Sign(ECDsa privateKey)
        => Signature = Convert.ToBase64String(privateKey.SignData(SignedContent(), HashAlgorithmName.SHA256));

    public bool IsSignedBy(string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(SignedContent(), Convert.FromBase64String(Signature), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(UpdateManifest))]
public partial class UpdateJsonContext : JsonSerializerContext;
