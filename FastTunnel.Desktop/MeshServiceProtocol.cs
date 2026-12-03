using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace FastTunnel.Desktop;

internal static class MeshServiceProtocol
{
    internal const string ServiceName = "FastTunnelMesh";
    internal const string PipeName = "FastTunnel.Mesh.v1";
    internal const string RegistryPath = @"Software\FastTunnel\MeshService";
    internal const string OwnerValue = "OwnerSid";
    internal const string StateValue = "UnattendedState";
    internal const int MaxFrame = 32 * 1024;

    [SupportedOSPlatform("windows")]
    internal static RegistryKey? OpenRegistry(bool writable = false)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return root.OpenSubKey(RegistryPath, writable);
    }

    internal static async Task<T?> ReadAsync<T>(PipeStream pipe, JsonTypeInfo<T> type, CancellationToken token)
    {
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxFrame)
            throw new InvalidDataException("Invalid mesh message length.");
        var payload = new byte[length];
        await pipe.ReadExactlyAsync(payload, token);
        try { return JsonSerializer.Deserialize(payload, type); }
        finally { Array.Clear(payload); }
    }

    internal static async Task WriteAsync<T>(PipeStream pipe, T value, JsonTypeInfo<T> type, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, type);
        try
        {
            if (payload.Length > MaxFrame)
                throw new InvalidDataException("Mesh message is too large.");
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            await pipe.WriteAsync(header, token);
            await pipe.WriteAsync(payload, token);
        }
        finally { Array.Clear(payload); }
    }

    internal sealed record Settings(string Host, int Port, string Token, string? Certificate, string? NodeFingerprint,
        bool Unattended);
    internal sealed record Request(string Operation, Settings? Settings = null);
    internal sealed record Reply(bool Ok, string Status, bool Unattended = false);
}

[JsonSerializable(typeof(MeshServiceProtocol.Request))]
[JsonSerializable(typeof(MeshServiceProtocol.Reply))]
internal sealed partial class MeshProtocolJsonContext : JsonSerializerContext;
