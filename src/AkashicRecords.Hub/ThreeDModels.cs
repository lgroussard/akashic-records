using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AkashicRecords.Hub;

/// <summary>Read-only access to model files in the server's explicitly mounted 3D source folder.</summary>
public static class ThreeDModels
{
    public const string FolderName = "3d-models-source";
    public const string CacheFolderName = "3d-cache";
    private const string ContentType = "model/gltf-binary";
    internal const long MaxModelBytes = 512L * 1024 * 1024;
    private static readonly SemaphoreSlim ConversionSlot = new(1, 1);

    public sealed record Model(string Id, string Path, long Size, string UpdatedAt);
    public sealed record Listing(bool Configured, List<Model> Models);

    public static void Map(WebApplication app, HubOptions options, IThreeDModelConverter converter)
    {
        app.MapGet("/3d/models", () =>
        {
            var root = SourceDirectory(options);
            if (!Directory.Exists(root)) return Results.Ok(new Listing(false, []));
            try
            {
                var models = EnumerateModels(root)
                    .Select(file => Describe(root, file))
                    .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return Results.Ok(new Listing(true, models));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.Problem("Le dossier des modèles 3D ne peut pas être lu : " + e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        app.MapGet("/3d/models/{id}/file", async (string id, HttpContext context) =>
        {
            if (id.Length != 64 || id.Any(c => !Uri.IsHexDigit(c)))
                return Results.BadRequest(new { error = "model id invalid" });
            var root = SourceDirectory(options);
            if (!Directory.Exists(root)) return Results.NotFound();

            try
            {
                var file = EnumerateModels(root).FirstOrDefault(f =>
                    string.Equals(Describe(root, f).Id, id, StringComparison.OrdinalIgnoreCase));
                if (file is null) return Results.NotFound();
                if (file.Extension.Equals(".glb", StringComparison.OrdinalIgnoreCase))
                    return Results.File(file.FullName, ContentType, file.Name, enableRangeProcessing: true);

                // Cache : l'id change dès que le .blend change (chemin + taille + date de modif).
                var cachePath = Path.Combine(CacheDirectory(options), id.ToLowerInvariant() + ".glb");
                if (File.Exists(cachePath))
                    return Results.File(cachePath, ContentType, Path.ChangeExtension(file.Name, ".glb")!, enableRangeProcessing: true);

                if (file.Length > MaxModelBytes)
                    return Results.Problem("Le fichier Blender dépasse la limite de conversion de 512 Mo.", statusCode: StatusCodes.Status413PayloadTooLarge);

                var temporaryDirectory = Path.Combine(Path.GetTempPath(), "akashic-3d-" + Guid.NewGuid().ToString("N"));
                var ownsTemporaryDirectory = false;
                var acquired = false;
                try
                {
                    await ConversionSlot.WaitAsync(context.RequestAborted);
                    acquired = true;

                    // Une requête concurrente a pu remplir le cache pendant l'attente du slot.
                    if (File.Exists(cachePath))
                        return Results.File(cachePath, ContentType, Path.ChangeExtension(file.Name, ".glb")!, enableRangeProcessing: true);

                    Directory.CreateDirectory(temporaryDirectory);
                    var output = Path.Combine(temporaryDirectory, "preview.glb");
                    await converter.ConvertAsync(file.FullName, output, context.RequestAborted);
                    var converted = new FileInfo(output);
                    if (!converted.Exists || converted.Length == 0)
                        throw new InvalidDataException("Blender n'a produit aucun fichier GLB.");
                    if (converted.Length > MaxModelBytes)
                        return Results.Problem("Le modèle converti dépasse la limite de 512 Mo.", statusCode: StatusCodes.Status413PayloadTooLarge);

                    if (TryStoreInCache(output, cachePath, app.Logger, id))
                        return Results.File(cachePath, ContentType, Path.ChangeExtension(file.Name, ".glb")!, enableRangeProcessing: true);

                    ownsTemporaryDirectory = true;
                    return new TemporaryModelResult(output, temporaryDirectory,
                        Path.ChangeExtension(file.Name, ".glb")!, id, app.Logger);
                }
                catch (Win32Exception e)
                {
                    app.Logger.LogWarning(e, "Blender could not start for 3D model {ModelId}", id);
                    return Results.Problem("Blender n'est pas installé ou accessible sur le serveur.", statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                catch (FileNotFoundException e)
                {
                    app.Logger.LogWarning(e, "Blender or its export script could not be found for 3D model {ModelId}", id);
                    return Results.Problem("Blender ou son script d'export est introuvable sur le serveur.", statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                catch (TimeoutException e)
                {
                    app.Logger.LogWarning(e, "Blender timed out for 3D model {ModelId}", id);
                    return Results.Problem("La conversion 3D a dépassé le délai maximal de 10 minutes.", statusCode: StatusCodes.Status504GatewayTimeout);
                }
                catch (InvalidDataException e)
                {
                    app.Logger.LogInformation(e, "Blender could not convert 3D model {ModelId}", id);
                    return Results.Problem(e.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    app.Logger.LogError(e, "3D model conversion failed for {ModelId}", id);
                    return Results.Problem("Le modèle 3D ne peut pas être lu ou converti.", statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                finally
                {
                    if (acquired) ConversionSlot.Release();
                    if (!ownsTemporaryDirectory) DeleteTemporaryDirectory(temporaryDirectory, app.Logger, id);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Results.Problem("Le modèle 3D ne peut pas être lu : " + e.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });
    }

    public static string SourceDirectory(HubOptions options) => Path.Combine(options.DataDir, FolderName);

    public static string CacheDirectory(HubOptions options) => Path.Combine(options.DataDir, CacheFolderName);

    /// <summary>Copie le GLB converti dans le cache (écriture atomique). Un échec n'est pas fatal.</summary>
    private static bool TryStoreInCache(string converted, string cachePath, ILogger logger, string modelId)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var partial = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.Copy(converted, partial, overwrite: true);
            File.Move(partial, cachePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Could not cache converted 3D model {ModelId}", modelId);
            return false;
        }
    }

    private static IEnumerable<FileInfo> EnumerateModels(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null) continue;
                if (entry is DirectoryInfo child) pending.Push(child);
                else if (entry is FileInfo file &&
                         (file.Extension.Equals(".blend", StringComparison.OrdinalIgnoreCase) ||
                          file.Extension.Equals(".glb", StringComparison.OrdinalIgnoreCase)))
                    yield return file;
            }
        }
    }

    private static Model Describe(string root, FileInfo file)
    {
        var relative = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
        var size = file.Length;
        var updated = file.LastWriteTimeUtc;
        var version = $"{relative}\n{size}\n{updated.Ticks}";
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version))).ToLowerInvariant();
        return new Model(id, relative, size, updated.ToString("O"));
    }

    private static void DeleteTemporaryDirectory(string path, ILogger logger, string modelId)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Could not remove temporary conversion files for 3D model {ModelId}", modelId);
        }
    }

    private sealed class TemporaryModelResult(string path, string directory, string fileName, string modelId, ILogger logger) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await Results.File(stream, ContentType, fileName).ExecuteAsync(context);
            }
            finally
            {
                DeleteTemporaryDirectory(directory, logger, modelId);
            }
        }
    }
}
