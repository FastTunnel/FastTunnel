using System.Text;
using System.Threading.Channels;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FastTunnel.Core.P2P;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? manualLifetime;
    private Channel<string>? manualCodes;
    private Task manualTask = Task.CompletedTask;
    private string? manualCode;

    private void ManualChanged(object? sender, RoutedEventArgs e)
    {
        if (initializingPreferences || updatingSwitches)
            return;
        if (ManualSwitch.IsChecked == true)
        {
            StartManualPair();
            if (manualLifetime is null)
                SetManualControls(false);
        }
        else
        {
            ManualSwitch.IsEnabled = false;
            manualLifetime?.Cancel();
            if (manualLifetime is null)
                SetManualControls(false);
        }
    }

    private void StartManualPair()
    {
        if (manualLifetime is not null || closing)
            return;
        if (!TryGetPort(ManualPort, out var port))
        {
            ManualLog.Text = "请输入 1–65535 的 TCP 端口。";
            return;
        }
        var input = ManualStun.Text?.Trim();
        var stun = input switch
        {
            null or "" => "stun:stun.cloudflare.com:3478",
            "-" => null,
            _ => input.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) ? input : $"stun:{input}",
        };
        if (stun is not null && !PeerManualPair.IsStunAddress(stun))
        {
            ManualLog.Text = "STUN 地址无效，例如 stun:stun.cloudflare.com:3478。";
            return;
        }

        var lifetime = new CancellationTokenSource();
        var codes = Channel.CreateBounded<string>(1);
        manualLifetime = lifetime;
        manualCodes = codes;
        manualCode = null;
        ManualLog.Text = ManualInput.Text = "";
        SetManualControls(true);
        var visitor = ManualRole.SelectedIndex == 1;
        manualTask = RunManualPairAsync(visitor, port, stun, codes, lifetime);
    }

    private async Task RunManualPairAsync(bool visitor, int port, string? stun, Channel<string> codes,
        CancellationTokenSource lifetime)
    {
        try
        {
            using var output = new PairWriter(line => Dispatcher.UIThread.Post(() =>
            {
                if (manualLifetime != lifetime)
                    return;
                if (line.StartsWith("RlRQQUlSMQ", StringComparison.Ordinal))
                {
                    manualCode = line;
                    ManualCodeOutput.Text = line;
                    ManualCodeOutput.IsVisible = true;
                    ManualCopy.IsEnabled = true;
                }
                else if (!line.Contains("按 Ctrl+C", StringComparison.Ordinal))
                {
                    AppendPairMessage(line);
                }
            }));
            await Task.Run(() => PeerManualPair.RunAsync(visitor, port, stun, async token => await codes.Reader.ReadAsync(token), output, lifetime.Token));
            AppendPairMessage("配对连接已结束。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            AppendPairMessage("配对已停止。");
        }
        catch (Exception error)
        {
            AppendPairMessage(error is OperationCanceledException ? "配对已超时，请重新开始。" : error.Message);
        }
        finally
        {
            manualLifetime = null;
            manualCodes = null;
            manualCode = null;
            lifetime.Dispose();
            SetManualControls(false);
        }
    }

    private void AppendPairMessage(string line)
    {
        var output = (ManualLog.Text ?? "") + line + Environment.NewLine;
        ManualLog.Text = output.Length > 8_000 ? output[^8_000..] : output;
        ManualLog.CaretIndex = ManualLog.Text.Length;
    }

    private void SetManualControls(bool active)
    {
        ManualRole.IsEnabled = ManualPort.IsEnabled = ManualStun.IsEnabled = !active;
        ManualInput.IsEnabled = ManualSend.IsEnabled = active;
        updatingSwitches = true;
        ManualSwitch.IsEnabled = !closing;
        ManualSwitch.IsChecked = active;
        updatingSwitches = false;
        ManualCopy.IsEnabled = false;
        if (!active)
        {
            ManualInput.Text = ManualCodeOutput.Text = "";
            ManualCodeOutput.IsVisible = false;
        }
    }

    private void SendManualCode(object? sender, RoutedEventArgs e)
    {
        if (ManualInput.Text?.Trim() is { Length: > 0 and <= 8192 } code
            && manualCodes?.Writer.TryWrite(code) == true)
            ManualInput.Text = "";
    }

    private async void CopyManualCode(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || manualCode is not { } code)
            return;
        try
        {
            await Clipboard.SetTextAsync(code);
            AppendPairMessage("配对码已复制。");
        }
        catch
        {
            AppendPairMessage("无法复制配对码，请检查剪贴板权限。");
        }
    }

    private sealed class PairWriter(Action<string> report) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override Task WriteLineAsync(string? value)
        {
            if (value is not null)
                report(value);
            return Task.CompletedTask;
        }
    }
}
