using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PulseDesk.Services;

public sealed record PawnIoInstallResult(bool Success, string Message);

public static class PawnIoService
{
    public const string Version = "2.2.0";
    public const string ExpectedSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    private const string EmbeddedResourceName = "PulseDesk.Assets.PawnIO_setup.exe";
    private static readonly Lazy<string> EmbeddedHash = new(
        () => Convert.ToHexString(SHA256.HashData(LoadVerifiedInstaller())));

    public static bool IsInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO", writable: false);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public static string GetEmbeddedInstallerHash() => EmbeddedHash.Value;

    public static async Task<PawnIoInstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (IsInstalled())
            return new PawnIoInstallResult(true, "PawnIO 已经安装");

        string? installerPath = null;
        try
        {
            var installerBytes = LoadVerifiedInstaller();
            var directory = Path.Combine(Path.GetTempPath(), "PulseDesk");
            Directory.CreateDirectory(directory);
            installerPath = Path.Combine(directory, $"PawnIO_setup_{Version}.exe");
            if (!File.Exists(installerPath) || !HasExpectedHash(installerPath))
                await File.WriteAllBytesAsync(installerPath, installerBytes, cancellationToken);

            TraceLog.Write("PawnIO: launching official installer with -install -silent");
            var startInfo = new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = "-install -silent",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("无法启动 PawnIO 安装程序");
            await process.WaitForExitAsync(cancellationToken);
            TraceLog.Write($"PawnIO: installer exited with code {process.ExitCode}");

            var installed = await WaitUntilInstalledAsync(TimeSpan.FromSeconds(6), cancellationToken);
            if (installed && process.ExitCode is 0 or 3010)
                return new PawnIoInstallResult(true, "PawnIO 传感器驱动安装成功");
            if (installed)
                return new PawnIoInstallResult(true, "PawnIO 传感器驱动已经可用");

            return process.ExitCode switch
            {
                1 => new PawnIoInstallResult(false, "PawnIO 安装失败：当前 Windows 版本不受支持（代码 1）"),
                3 => new PawnIoInstallResult(false, "PawnIO 安装失败：驱动文件或服务安装未完成（代码 3）"),
                4 => new PawnIoInstallResult(false, "PawnIO 安装失败：驱动服务无法启动（代码 4）"),
                _ => new PawnIoInstallResult(false, $"PawnIO 安装程序返回代码 {process.ExitCode}，请检查系统安全软件或稍后重试")
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new PawnIoInstallResult(false, "已取消 PawnIO 安装授权");
        }
        catch (OperationCanceledException)
        {
            return new PawnIoInstallResult(false, "PawnIO 安装已取消");
        }
        catch (Exception ex)
        {
            TraceLog.Write($"PawnIO install exception: {ex}");
            return new PawnIoInstallResult(false, $"PawnIO 安装失败：{ex.Message}");
        }
    }

    private static byte[] LoadVerifiedInstaller()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName)
                           ?? throw new InvalidOperationException("程序中缺少内置的 PawnIO 安装资源");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!hash.Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("内置 PawnIO 安装包的 SHA-256 校验失败，已停止执行");
        return bytes;
    }

    private static bool HasExpectedHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return hash.Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> WaitUntilInstalledAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (IsInstalled())
                return true;
            await Task.Delay(250, cancellationToken);
        }
        return IsInstalled();
    }
}
