using System.Diagnostics;
using System.Security.Cryptography;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Sync;

// « La vente aux enchères »: the sale's sentences, then the picture of the lot shown and of every one after it. Nothing said
// here tells the rank of a lot.
public sealed partial class LadderWorker
{
    /// <summary>« La vente aux enchères » is on screen: its pictures are made before the other games'.</summary>
    public volatile bool AuctionFirst;

    private async Task<bool> AuctionAsync()
    {
        var repo = new LadderRepository(new SqliteConnectionFactory());
        if (repo.Current(AuctionSale.Kind) is not { } game || AuctionSale.FromJson(game.State) is not { IsOver: false } sale) return false;
        var lot = sale.NextPicture(repo.Shots(game.Id, 0).Select(s => s.Stage).ToHashSet());
        if (lot == 0 || !CanWork()) return false;
        try
        {
            var stages = repo.Stages(game.Id, 0);
            if (stages.Count < LadderMath.Stages)
            {
                Say("Écriture du catalogue de la vente…");
                await WriteStagesAsync(repo, game, sale.Twist, 0);
                return Done();
            }
            Say($"Image du lot {lot} en préparation…");
            var stage = sale.Stage(lot);
            var watch = Stopwatch.StartNew();
            var made = await ComfyUi.Instance.GenerateAsync(Named(LadderPrompts.RunPicturePrompt(stages.First(s => s.Position == stage).Picture, sale.Twist, stage), LadderCriteria.Named(game.Subject)),
                LadderPrompts.PictureSide, LadderPrompts.PictureSide, 1, null);
            LastTook["image"] = watch.Elapsed;
            try
            {
                var jpeg = await Task.Run(() => SlotCompute.Jpeg(made[0]));
                repo.AddShot(game.Id, 0, stage, LadderRepository.StorePicture(jpeg));
                CryptographicOperations.ZeroMemory(jpeg);
            }
            finally { CryptographicOperations.ZeroMemory(made[0]); }
            return Done();
        }
        catch (Exception ex) { return Failed(ex); }
    }
}
