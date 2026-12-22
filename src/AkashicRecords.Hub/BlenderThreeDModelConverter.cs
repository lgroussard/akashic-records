using System.Diagnostics;
using System.IO;
using System.Text;

namespace AkashicRecords.Hub;

public interface IThreeDModelConverter
{
    Task ConvertAsync(string sourcePath, string targetPath, CancellationToken cancellationToken);
}

internal sealed class BlenderThreeDModelConverter(string executable) : IThreeDModelConverter
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);
    private const string ScriptFileName = "blender_export.py";

    public async Task ConvertAsync(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        var workingDirectory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Temporary model directory is missing.");
        var scriptPath = Path.Combine(AppContext.BaseDirectory, ScriptFileName);
        if (!File.Exists(scriptPath))
            throw new FileNotFoundException("Script d'export Blender introuvable : " + scriptPath, scriptPath);
        var configPath = Path.Combine(workingDirectory, "blender-config");
        Directory.CreateDirectory(configPath);

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in new[]
        {
            "--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "1",
            "--python", scriptPath, "--", sourcePath, targetPath,
        })
            start.ArgumentList.Add(argument);
        start.Environment["HOME"] = workingDirectory;
        start.Environment["BLENDER_USER_CONFIG"] = configPath;
        start.Environment["XDG_CACHE_HOME"] = workingDirectory;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Blender n'a pas démarré.");
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            while (!process.HasExited)
            {
                if (File.Exists(targetPath) && new FileInfo(targetPath).Length > ThreeDModels.MaxModelBytes)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    await process.WaitForExitAsync(CancellationToken.None);
                    await Task.WhenAll(stdout, stderr);
                    throw new InvalidDataException("Le modèle converti dépasse la limite de 512 Mo.");
                }
                await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
            }
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException("Blender a dépassé le délai de conversion de 10 minutes.");
        }

        await Task.WhenAll(stdout, stderr);
        if (process.ExitCode != 0)
            throw new InvalidDataException($"Blender n'a pas pu exporter le modèle (code {process.ExitCode}).");
    }
}
