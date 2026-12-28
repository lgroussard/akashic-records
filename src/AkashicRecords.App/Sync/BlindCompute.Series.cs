using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Sync;

// A whole game asked by the phone at once ("game" jobs, GameSeries): one piece per pass, so that an edit or a screenshot asked
// meanwhile never waits for the end of it. The job stays in the box until its last piece: Akashic closed or the computer off,
// the work goes on from the last piece kept. The phone may be closed all along.
public sealed partial class BlindCompute
{
    private const int Tries = 3;
    // What failed: how many times in a row and until when it rests, by job.
    private readonly Dictionary<string, (int Count, DateTime Until)> _failed = new(StringComparer.Ordinal);

    private sealed record SeriesJob(string Name, JsonObject Json, byte[] Key);

    /// <summary>One piece of a game waiting. True when there is more to do at once.</summary>
    private async Task<bool> SeriesAsync(CacheClient box, List<SeriesJob> jobs)
    {
        ComfyUi.Background.Value = true; // what the user asks elsewhere goes first (within this method only)
        // The game open on this computer makes its own pictures: never both at once.
        if (ComfyUi.Instance.UserWaiting || StyleTrainer.Busy || LadderWorker.Instance.Running) return false;
        var now = DateTime.UtcNow;
        var job = jobs.Where(j => !_failed.TryGetValue(j.Name, out var f) || f.Until <= now)
            // The five or six pictures of a conquest, a chess series or a sale before the 45 of the floors; then the newest.
            .OrderBy(j => GameState.Kind((string?)j.Json["state"]).Length == 0).ThenByDescending(j => (string?)j.Json["at"] ?? "", StringComparer.Ordinal).FirstOrDefault();
        if (job is null) return false;

        var stateName = ComputeBox.ResultName(job.Name);
        JsonObject? state = null;
        if (await box.GetAsync(stateName) is { } kept && ComputeBox.OpenResult(job.Key, job.Name, kept) is { } plain)
        {
            state = ComputeBox.Unpack(plain).Json;
            CryptographicOperations.ZeroMemory(plain);
        }
        var series = new GameSeries(job.Json, state);
        if (AppPaths.InSlot) SkipWhatIsHere(series);

        GameSeries.Piece? piece = null;
        if (!series.Finished)
        {
            try
            {
                piece = await series.StepAsync(new SeriesEngine(box));
                _failed.Remove(job.Name);
            }
            catch (Exception ex) when (ex is not HubException)
            {
                var count = _failed.GetValueOrDefault(job.Name).Count + 1;
                if (count < Tries)
                {
                    _failed[job.Name] = (count, DateTime.UtcNow.AddMinutes(1));
                    return jobs.Count > 1;
                }
                _failed.Remove(job.Name);
                series.GiveUp(ex.Message);
            }
        }
        try
        {
            if (await box.HeadAsync(job.Name) is null) return true; // withdrawn meanwhile (another game was started)
            // The piece before the state that tells of it.
            if (piece is not null) await PutAsync(box, job, "\n" + piece.Id, new JsonObject { ["error"] = null }, piece.Jpeg);
            await PutAsync(box, job, "", series.State, Array.Empty<byte>());
            if (await box.HeadAsync(job.Name) is null)
            {
                // Withdrawn while they were sent: nobody would fetch them.
                if (piece is not null) await box.DeleteAsync(ComputeBox.PieceName(job.Name, piece.Id));
                await box.DeleteAsync(stateName);
                return true;
            }
            if (series.Finished) await box.DeleteAsync(job.Name);
            return true;
        }
        finally { if (piece is not null) CryptographicOperations.ZeroMemory(piece.Jpeg); }
    }

    private static async Task PutAsync(CacheClient box, SeriesJob job, string suffix, JsonObject head, byte[] data)
    {
        var plain = ComputeBox.Pack(head, data);
        try { await box.PutAsync(ComputeBox.ResultName(job.Name + suffix), ComputeBox.SealResult(job.Key, job.Name + suffix, plain), ComputeBox.ResultLabel); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    // This computer is opened on the phone's own data: what it already made of this game is not made again.
    private static void SkipWhatIsHere(GameSeries series)
    {
        if (!DateTime.TryParse(series.GameAt, out var at)) return;
        var repo = new LadderRepository(new SqliteConnectionFactory());
        if (repo.Games().FirstOrDefault(g => Math.Abs((g.CreatedAt - at).TotalSeconds) < 1) is not { } game) return;
        series.AlreadyThere(repo.Stages(game.Id, series.Round), repo.Shots(game.Id, series.Round).Select(s => s.Stage));
    }

    private sealed class SeriesEngine(CacheClient box) : GameSeries.IEngine
    {
        public Task<string> AskAsync(string question, int length) => ComfyUi.Instance.AskAsync(question, length);

        public async Task<byte[]> PictureAsync(string prompt, int side, int storedSide, IReadOnlyList<JsonObject> styles)
        {
            var keys = new List<byte[]>();
            try
            {
                var layers = new JsonArray(styles.SelectMany(s => (JsonArray)s["layers"]!).Select(l => l!.DeepClone()).ToArray());
                var png = (await ComfyUi.Instance.GenerateAsync(prompt, side, side, 1, Styles(layers, box, keys)))[0];
                try { return await Task.Run(() => side == storedSide ? SlotCompute.Jpeg(png) : LadderWorker.Small(png, storedSide)); }
                finally { CryptographicOperations.ZeroMemory(png); }
            }
            finally { foreach (var k in keys) CryptographicOperations.ZeroMemory(k); }
        }

        public Task<string> ZonesAsync(byte[] picture, string hint) => LadderWorker.ZonesAsync(picture, hint);
    }
}
