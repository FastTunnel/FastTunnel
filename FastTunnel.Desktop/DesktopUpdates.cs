using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace FastTunnel.Desktop;

internal sealed class DesktopUpdates(HttpClient http, string directory)
{
    private const string LatestRelease = "https://api.github.com/repos/FastTunnel/FastTunnel/releases/latest";
    private const string Releases = "https://github.com/FastTunnel/FastTunnel/releases/";
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    internal async Task<Release?> CheckAsync(bool installed, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("FastTunnel-Desktop");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var release = await response.Content.ReadFromJsonAsync(DesktopWebJsonContext.Default.GitHubRelease, cancellationToken);
        if (release?.Tag is not { Length: > 0 } tag ||
            !tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+') ||
            !Version.TryParse(tag.TrimStart('v', 'V').Split('-', '+')[0], out var version) ||
            version.Build < 0 || version.Revision >= 0)
            return null;

        var packageVersion = "v" + tag.TrimStart('v', 'V').Replace('+', '_');
        string[] installers =
        [
            $"FastTunnel-Desktop-{packageVersion}-Setup-windows-x64.msi",
            $"FastTunnel-Desktop-{packageVersion}-Setup-windows-x64-unsigned.msi",
            "FastTunnel-Desktop-Setup-windows-x64.msi",
            "FastTunnel-Desktop-Setup-windows-x64-unsigned.msi",
            "FastTunnel-Client-Setup-win-x64.msi",
            "FastTunnel-Client-Setup-win-x64-unsigned.msi",
            "FastTunnel-Setup-win-x64.msi",
            "FastTunnel-Setup-win-x64-unsigned.msi",
        ];
        var names = installed ? installers : [.. installers,
            $"FastTunnel-Desktop-{packageVersion}-Portable-windows-x64.zip",
            "FastTunnel-Desktop-Portable-windows-x64.zip", "FastTunnel-Client-win-x64.zip", "FastTunnel-Desktop-win-x64.zip"];
        var releaseTag = Uri.EscapeDataString(tag);
        var releasePage = new Uri(Releases + "tag/" + releaseTag);
        foreach (var name in names)
        {
            var asset = release.Assets?.FirstOrDefault(candidate => candidate.Name == name);
            if (asset is not { Size: > 0, Digest: { Length: 71 } digest } ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigit))
                continue;

            var url = new Uri(Releases + "download/" + releaseTag + "/" + name);
            return new Release(version, releasePage, release.Body, new Package(version, name, url, asset.Size, digest[7..].ToUpperInvariant()));
        }

        return new Release(version, releasePage, release.Body, null);
    }

    internal long DownloadedBytes(Package package)
    {
        var file = new FileInfo(PackagePath(package) + ".part");
        return file.Exists ? Math.Min(file.Length, package.Size) : 0;
    }

    internal async Task<string> DownloadAsync(Package package, IProgress<long> progress, CancellationToken cancellationToken)
    {
        var path = PackagePath(package);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 锁住从读取本地断点到校验和改名的整个过程，防止两个客户端实例同时写入。
        using var downloadLock = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(path) && await IsValidAsync(path, package, cancellationToken))
        {
            progress.Report(package.Size);
            return path;
        }

        var partial = path + ".part";
        long offset;
        using (var target = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, useAsync: true))
        {
            if (target.Length > package.Size)
                target.SetLength(0);
            offset = target.Length;
            progress.Report(offset);
            if (offset < package.Size)
                await TransferAsync(package, target, offset, progress, cancellationToken);
        }

        if (!await IsValidAsync(partial, package, cancellationToken))
        {
            File.Delete(partial);
            throw new InvalidDataException("更新包校验失败，请重新下载。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        File.Move(partial, path, overwrite: true);
        return path;
    }

    private async Task TransferAsync(Package package, FileStream target, long offset, IProgress<long> progress,
        CancellationToken cancellationToken)
    {
        using var rangeResponse = await RequestDownloadAsync(package.Url, offset, cancellationToken);
        using var fallback = offset > 0 && rangeResponse.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
            ? await RequestDownloadAsync(package.Url, 0, cancellationToken) : null;
        var response = fallback ?? rangeResponse;
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.OK)
        {
            target.SetLength(0);
            offset = 0;
            progress.Report(0);
        }
        else if (response.StatusCode != HttpStatusCode.PartialContent ||
            response.Content.Headers.ContentRange is not { Unit: "bytes", From: var from, To: var to, Length: var length } ||
            from != offset || to != package.Size - 1 || length != package.Size)
        {
            throw new HttpRequestException("更新服务器返回了无效的下载范围。");
        }
        if (response.Content.Headers.ContentLength is long expected && expected != package.Size - offset)
            throw new HttpRequestException("更新服务器返回了无效的文件长度。");

        target.Position = offset;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[128 * 1024];
        var lastReport = Environment.TickCount64;
        while (offset < package.Size)
        {
            idle.CancelAfter(ReadTimeout);
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, package.Size - offset)), idle.Token);
            if (read == 0)
                throw new IOException("更新下载提前结束。");

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            offset += read;
            if (Environment.TickCount64 - lastReport >= 100 || offset == package.Size)
            {
                progress.Report(offset);
                lastReport = Environment.TickCount64;
            }
        }
    }

    private async Task<HttpResponseMessage> RequestDownloadAsync(Uri url, long offset, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("FastTunnel-Desktop");
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private string PackagePath(Package package) =>
        Path.Combine(directory, package.Version.ToString(3), package.Sha256, package.Name);

    internal static async Task<bool> IsValidAsync(string path, Package package, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        return file.Length == package.Size &&
            Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)) == package.Sha256;
    }

    internal sealed record Release(Version Version, Uri Page, string? Notes, Package? Package);
    internal sealed record Package(Version Version, string Name, Uri Url, long Size, string Sha256);

    internal sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? Tag, string? Body, ReleaseAsset[]? Assets);
    internal sealed record ReleaseAsset(string? Name, long Size, string? Digest);
}
