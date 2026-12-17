using System.Text.Json;

namespace SWFactory.Infrastructure.Persistence;

internal sealed class JsonDocumentStore<T>(string directory) where T : class
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task SaveAsync(Guid id, T value, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{id:D}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, Path.Combine(directory, $"{id:D}.json"), overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<T?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, $"{id:D}.json");
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException($"Run {id:D} contains no data.");
    }
}
