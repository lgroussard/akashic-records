using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkashicRecords.Domain;
using AkashicRecords.Hub;
using AkashicRecords.Hub.SmokeTest;

// Smoke test of the Akashic sync hub (MOBILITE-SYNC.md, section 8).
// Starts the real hub (Kestrel + SQLite + blob files) on a free local port with a throw-away data
// folder, then plays simulated devices ("pc", "phone") against it over HTTP, each one paired and
// carrying its own token.

var failures = 0;
var passed = 0;

void Check(bool ok, string what)
{
    if (ok) { passed++; Console.WriteLine($"    ok    {what}"); }
    else { failures++; Console.WriteLine($"    FAIL  {what}"); }
}

async Task Scenario(string name, Func<TestHub, Task> body, Action<TestHub>? setup = null)
{
    Console.WriteLine($"\n[{name}]");
    var hub = new TestHub();
    setup?.Invoke(hub);
    try
    {
        await hub.StartAsync();
        await body(hub);
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"    FAIL  exception: {ex.GetType().Name}: {ex.Message}");
    }
    finally
    {
        await hub.DisposeAsync();
    }
}

Recipe Ramen(string title = "Ramen shoyu", string notes = "") => new()
{
    Title = title,
    Category = "Ramen",
    Ingredients = "nouilles\nbouillon\nsauce soja",
    Instructions = "Chauffer le bouillon. Cuire les nouilles.",
    Notes = notes,
    Tags = "japon, soupe",
    Servings = 2,
    CreatedAt = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc),
};

HttpClient WithToken(TestHub hub, string token)
{
    var c = hub.Anonymous();
    c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    return c;
}

// ------------------------------------------------------------------------------------------

await Scenario("1. Aller simple : le PC cree, le telephone recoit", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");

    var id = pc.Create(Ramen());
    await pc.SyncAsync();
    await phone.SyncAsync();

    var got = phone.Get(id);
    Check(got is not null && got.Title == "Ramen shoyu" && got.Servings == 2 && got.Ingredients.Contains("bouillon"),
        "le telephone lit la recette complete creee sur le PC");
    Check(phone.State[id].Rev == 1 && pc.State[id].Rev == 1, "revision 1 attribuee par le hub, connue des deux");
    Check(pc.Snapshot() == phone.Snapshot(), "les deux repliques sont identiques");
});

await Scenario("2. Idempotence : pousser deux fois le meme lot", async hub =>
{
    var pc = await hub.Device("pc");
    pc.Create(Ramen("A"));
    pc.Create(Ramen("B"));
    pc.Create(Ramen("C"));
    var batch = pc.Outbox.ToList();

    var first = await pc.PushRawAsync(batch);
    var journalBefore = await pc.PullRawAsync(0, 1000);

    // Same batch again, same mutation ids: what a client does when the answer got lost.
    var second = await pc.PushRawAsync(batch);
    var third = await pc.PushRawAsync(batch);
    var journalAfter = await pc.PullRawAsync(0, 1000);

    Check(first.Results.All(r => r.Status == MutationStatus.Accepted), "1er envoi : 3 mutations acceptees");
    Check(second.Results.All(r => r.Status == MutationStatus.Duplicate) && third.Results.All(r => r.Status == MutationStatus.Duplicate),
        "2e et 3e envois : reconnus comme doublons");
    Check(second.Results.Select(r => (r.Rev, r.Seq)).SequenceEqual(first.Results.Select(r => (r.Rev, r.Seq))),
        "le doublon recoit la meme revision et le meme seq que l'original");
    Check(journalAfter.Rows.Count == 3 && journalAfter.HeadSeq == journalBefore.HeadSeq,
        "le journal n'a pas grossi (3 lignes, meme tete)");
    Check(journalAfter.Rows.All(r => r.Rev == 1), "aucune revision n'a ete incrementee par le renvoi");
});

await Scenario("3. Conflit : base_rev perimee", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var id = pc.Create(Ramen());
    await pc.SyncAsync();
    await phone.SyncAsync();

    // Both edit revision 1 while "offline".
    pc.Save(id, Ramen(notes: "version PC"));
    phone.Save(id, Ramen(notes: "version telephone"));

    await pc.SyncAsync(); // the PC gets there first -> rev 2
    var headBefore = (await pc.PullRawAsync(0, 1)).HeadSeq;
    var answer = await phone.PushOnceAsync(); // base_rev 1, hub is at 2
    var res = answer.Results.Single();

    Check(res.Status == MutationStatus.Conflict, "le hub repond 'conflict'");
    Check(res.Rev == 2 && res.Current is not null && res.Current.Rev == 2, "il renvoie la revision courante (2)");
    Check(res.Current?.LastDevice == "pc" && res.Current.Payload?.GetProperty("Notes").GetString() == "version PC",
        "il renvoie l'etat courant : la version du PC, auteur 'pc'");
    Check(answer.HeadSeq == headBefore, "rien n'a ete ecrit dans le journal");

    // Last-writer-wins per entity: the phone re-pushes its whole version on top of rev 2.
    await phone.SyncAsync();
    await pc.SyncAsync();
    Check(pc.Get(id)?.Notes == "version telephone" && phone.Get(id)?.Notes == "version telephone",
        "apres resolution (dernier gagnant par entite) les deux ont la version du telephone");
    Check(pc.State[id].Rev == 3 && pc.Snapshot() == phone.Snapshot(), "revision 3 partout, repliques identiques");
});

await Scenario("4. Pierres tombales via pull", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var keep = pc.Create(Ramen("A garder"));
    var gone = pc.Create(Ramen("A supprimer"));
    await pc.SyncAsync();
    await phone.SyncAsync();
    Check(phone.Get(gone) is not null, "le telephone a la recette avant suppression");

    pc.Delete(gone);
    await pc.SyncAsync();

    var delta = await phone.PullRawAsync(phone.Cursor, 100);
    var tomb = delta.Rows.SingleOrDefault();
    Check(tomb is not null && tomb.Deleted && tomb.EntityId == gone && tomb.Payload is null && tomb.Rev == 2,
        "le pull livre une ligne tombale (deleted=true, sans payload, rev 2)");

    await phone.SyncAsync();
    Check(phone.Get(gone) is null && phone.State[gone].Deleted, "le telephone applique la suppression");
    Check(phone.Get(keep) is not null, "l'autre recette est intacte");

    // An edit made against the pre-delete revision must not silently resurrect it.
    var late = await hub.Device("tablet");
    var stale = await late.PushRawAsync(new[]
    {
        new Mutation(Guid.NewGuid().ToString(), "Recipe", gone, 1, JsonSerializer.SerializeToElement(Ramen("zombie")), false),
    });
    Check(stale.Results.Single().Status == MutationStatus.Conflict && stale.Results.Single().Current?.Deleted == true,
        "une edition basee sur l'ancienne revision est refusee, avec l'etat 'supprime'");

    // A brand-new device replaying the whole journal ends in the same state.
    var fresh = await hub.Device("fresh");
    await fresh.SyncAsync();
    Check(fresh.Snapshot() == pc.Snapshot() && pc.Snapshot() == phone.Snapshot(),
        "un appareil neuf qui rejoue tout le journal arrive au meme etat");
});

await Scenario("5. Convergence : editions entrelacees, ordre de synchro aleatoire (40 tirages)", async hub =>
{
    var diverged = 0;
    var conflicts = 0;
    var mutations = 0;
    for (var seed = 1; seed <= 40; seed++)
    {
        var rng = new Random(seed);
        // Small pull pages on purpose, to exercise the cursor.
        var pc = await hub.Device($"pc-{seed}", 3);
        var phone = await hub.Device($"phone-{seed}", 2);
        var devices = new[] { pc, phone };
        var ids = new List<string>();

        for (var step = 0; step < 60; step++)
        {
            var d = devices[rng.Next(2)];
            var known = d.State.Where(kv => !kv.Value.Deleted).Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
            switch (rng.Next(10))
            {
                case 0 or 1:
                    ids.Add(d.Create(Ramen($"R{seed}-{step}")));
                    mutations++;
                    break;
                case 2 when known.Count > 0:
                    d.Delete(known[rng.Next(known.Count)]);
                    mutations++;
                    break;
                case 3 or 4 or 5 or 6 when known.Count > 0:
                    d.Save(known[rng.Next(known.Count)], Ramen($"R{seed}", notes: $"{d.Id} pas {step}"));
                    mutations++;
                    break;
                case 7:
                    await d.SyncAsync();
                    break;
                case 8:
                    await d.PullAsync(); // pull only, pending edits stay in the outbox
                    break;
                default:
                    if (d.Outbox.Count > 0) await d.PushOnceAsync(); // push only, conflicts left pending
                    break;
            }
        }

        // Silence: everybody syncs, in a random order, until nothing moves.
        foreach (var d in devices.OrderBy(_ => rng.Next())) await d.SyncAsync();
        foreach (var d in devices.OrderBy(_ => rng.Next())) await d.SyncAsync();

        conflicts += pc.ConflictsSeen + phone.ConflictsSeen;
        // Whole replicas are compared: the hub is shared across the 40 draws, so each pair also
        // carries (and edits) the entities left by the previous pairs.
        if (pc.Snapshot() != phone.Snapshot() || pc.Outbox.Count + phone.Outbox.Count > 0) diverged++;
        else if (ids.Any(i => !pc.State.ContainsKey(i))) diverged++;
    }
    Check(diverged == 0, $"40 tirages, {mutations} mutations, {conflicts} conflits resolus : PC et telephone identiques a chaque fois");

    var all = new List<LogRow>();
    var probe = await hub.Device("probe");
    long cursor = 0;
    while (true)
    {
        var page = await probe.PullRawAsync(cursor, 7);
        all.AddRange(page.Rows);
        cursor = page.NextCursor;
        if (!page.HasMore) break;
    }
    Check(all.Count > 0 && all.Zip(all.Skip(1)).All(p => p.Second.Seq > p.First.Seq),
        $"journal pagine ({all.Count} lignes) : seq strictement croissant, aucune ligne en double");
    Check(all.GroupBy(r => r.EntityId).All(g => g.Select(r => r.Rev).SequenceEqual(Enumerable.Range(1, g.Count()).Select(i => (long)i))),
        "par entite, les revisions du journal sont 1, 2, 3... sans trou ni doublon");

    // The snapshot path must land on exactly the same state as replaying the journal.
    var viaJournal = await hub.Device("via-journal");
    await viaJournal.SyncAsync();
    var viaSnapshot = await hub.Device("via-snapshot");
    var pages = await viaSnapshot.ResyncFromSnapshotAsync(pageSize: 25);
    Check(pages > 1 && viaSnapshot.Snapshot() == viaJournal.Snapshot() && viaSnapshot.Cursor == viaJournal.Cursor,
        $"un appareil charge par /snapshot ({pages} pages) a le meme etat et le meme curseur qu'un appareil qui rejoue le journal");
});

await Scenario("6. Horloges : l'ordre vient du seq, pas de l'heure", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var id = pc.Create(Ramen());
    await pc.SyncAsync();
    await phone.SyncAsync();

    // The phone "lives" ten years in the past; it still writes last, so it must be last.
    var old = Ramen(notes: "ecrit par un telephone dont l'horloge retarde");
    old.CreatedAt = new DateTime(2016, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    pc.Save(id, Ramen(notes: "PC, horloge juste"));
    await pc.SyncAsync();
    await phone.SyncAsync();
    phone.Save(id, old);
    await phone.SyncAsync();
    await pc.SyncAsync();

    var rows = (await pc.PullRawAsync(0, 100)).Rows;
    Check(rows.Select(r => r.Rev).SequenceEqual(new long[] { 1, 2, 3 }) && rows[^1].DeviceId == "phone",
        "la mutation arrivee en dernier a le seq et la revision les plus hauts");
    Check(pc.Get(id)?.Notes.StartsWith("ecrit par un telephone") == true, "le PC adopte la version arrivee en dernier");
});

await Scenario("7. Redemarrage du hub : journal et appairages survivent", async hub =>
{
    var pc = await hub.Device("pc");
    var id = pc.Create(Ramen());
    await pc.SyncAsync();
    pc.Save(id, Ramen(notes: "v2"));
    await pc.SyncAsync();
    var before = await pc.PullRawAsync(0, 100);

    await hub.RestartAsync(); // stops Kestrel, reopens the same data folder

    var after = await pc.PullRawAsync(0, 100); // same token as before the restart
    Check(before.Rows.Count == 2 && after.Rows.Select(r => (r.Seq, r.Rev, r.DeviceId)).SequenceEqual(before.Rows.Select(r => (r.Seq, r.Rev, r.DeviceId))),
        "apres redemarrage, le jeton du PC marche encore et le journal est identique");

    var phone = await hub.Device("phone");
    await phone.SyncAsync();
    phone.Save(id, Ramen(notes: "v3 apres redemarrage"));
    await phone.SyncAsync();
    var rows = (await phone.PullRawAsync(0, 100)).Rows;
    Check(rows.Count == 3 && rows[^1].Rev == 3 && rows[^1].Seq > before.HeadSeq,
        "le hub relance reprend la numerotation la ou elle s'etait arretee (rev 3)");
});

await Scenario("8. Entrees invalides", async hub =>
{
    var pc = await hub.Device("pc");
    var http = pc.Http;

    var bad = await http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
    {
        new(Guid.NewGuid().ToString(), "Film", "x", 0, JsonSerializer.SerializeToElement(new { a = 1 }), false),
    }), SimDevice.Wire);
    Check(bad.StatusCode == HttpStatusCode.BadRequest, "type d'entite absent de la configuration -> 400");

    var noList = await http.PostAsync("/sync/push", new StringContent("{}", Encoding.UTF8, "application/json"));
    Check(noList.StatusCode == HttpStatusCode.BadRequest, "lot sans mutations -> 400");

    var notObject = await http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
    {
        new(Guid.NewGuid().ToString(), "Recipe", "x", 0, JsonSerializer.SerializeToElement("texte"), false),
    }), SimDevice.Wire);
    Check(notObject.StatusCode == HttpStatusCode.BadRequest, "payload qui n'est pas un objet JSON -> 400");

    var neg = await http.GetAsync("/sync/pull?since=-1");
    Check(neg.StatusCode == HttpStatusCode.BadRequest, "curseur negatif -> 400");

    var empty = await http.GetFromJsonAsync<PullResponse>("/sync/pull", SimDevice.Wire);
    Check(empty is { Rows.Count: 0, NextCursor: 0, HasMore: false }, "hub vide : pull renvoie un journal vide, curseur 0");
});

await Scenario("9. Appairage et jetons", async hub =>
{
    var anon = hub.Anonymous();
    var push = new PushRequest(null, new List<Mutation>
    {
        new(Guid.NewGuid().ToString(), "Recipe", Guid.NewGuid().ToString(), 0, JsonSerializer.SerializeToElement(Ramen("intrus")), false),
    });

    // --- no token
    var health = await anon.GetAsync("/health");
    Check(health.StatusCode == HttpStatusCode.OK, "/health repond sans jeton");
    var codes = new[]
    {
        (await anon.PostAsJsonAsync("/sync/push", push, SimDevice.Wire)).StatusCode,
        (await anon.GetAsync("/sync/pull?since=0")).StatusCode,
        (await anon.GetAsync("/snapshot")).StatusCode,
        (await anon.PostAsync("/media", new ByteArrayContent(new byte[] { 1, 2, 3 }))).StatusCode,
        (await anon.GetAsync("/media/" + new string('a', 64))).StatusCode,
    };
    Check(codes.All(c => c == HttpStatusCode.Unauthorized), "sans jeton : push, pull, snapshot, depot et lecture de blob -> 401");

    // --- wrong token
    var wrong = WithToken(hub, "ceci-n-est-pas-un-jeton");
    Check((await wrong.PostAsJsonAsync("/sync/push", push, SimDevice.Wire)).StatusCode == HttpStatusCode.Unauthorized
          && (await wrong.GetAsync("/sync/pull")).StatusCode == HttpStatusCode.Unauthorized,
        "mauvais jeton -> 401");
    Check(hub.Store.HeadSeq() == 0, "aucune de ces tentatives n'a ecrit au journal");

    // --- pairing
    var badCode = await anon.PostAsJsonAsync("/auth/pair", new PairRequest("00000000", "phone", "Telephone"), SimDevice.Wire);
    Check(badCode.StatusCode == HttpStatusCode.Forbidden, "appairage sans code valide -> 403");

    var code = hub.Store.CreatePairCode(10);
    var phone = await SimDevice.PairAsync(hub.Address, code, "phone");
    Check(phone.Token.Length >= 40, "code valide -> un jeton pour l'appareil");
    var reuse = await anon.PostAsJsonAsync("/auth/pair", new PairRequest(code, "voleur", "x"), SimDevice.Wire);
    Check(reuse.StatusCode == HttpStatusCode.Forbidden, "le meme code une 2e fois -> 403 (usage unique)");

    var id = phone.Create(Ramen());
    await phone.SyncAsync();
    var row = (await phone.PullRawAsync(0, 10)).Rows.Single();
    Check(row.DeviceId == "phone", "avec le jeton, l'ecriture passe et l'auteur inscrit est l'appareil du jeton");

    var spoof = await phone.Http.PostAsJsonAsync("/sync/push", new PushRequest("pc", push.Mutations), SimDevice.Wire);
    Check(spoof.StatusCode == HttpStatusCode.Forbidden, "se declarer comme un autre appareil -> 403");

    // --- brute force: a valid code is burnt after 5 wrong guesses
    var victim = hub.Store.CreatePairCode(10);
    for (var i = 0; i < HubStore.MaxPairFailures; i++)
        await anon.PostAsJsonAsync("/auth/pair", new PairRequest($"9999000{i}", "x", "x"), SimDevice.Wire);
    var burnt = await anon.PostAsJsonAsync("/auth/pair", new PairRequest(victim, "x", "x"), SimDevice.Wire);
    Check(burnt.StatusCode == HttpStatusCode.Forbidden, "apres 5 codes faux, le code en attente est grille (pas de devinette possible)");

    // --- one token per device, revocation, re-pairing
    var pc = await hub.Device("pc");
    Check(pc.Token != phone.Token, "chaque appareil a son propre jeton");
    Check(hub.Store.Revoke("phone"), "revocation du telephone cote hub");
    Check((await phone.Http.GetAsync("/sync/pull")).StatusCode == HttpStatusCode.Unauthorized, "jeton revoque -> 401");
    Check((await pc.Http.GetAsync("/sync/pull")).StatusCode == HttpStatusCode.OK, "le jeton du PC n'est pas touche");

    var phone2 = await hub.Device("phone");
    Check((await phone2.Http.GetAsync("/sync/pull")).StatusCode == HttpStatusCode.OK
          && (await phone.Http.GetAsync("/sync/pull")).StatusCode == HttpStatusCode.Unauthorized,
        "re-appairage du meme appareil : nouveau jeton valable, l'ancien reste mort");

    // --- nothing usable at rest
    // Database, its write-ahead log and the request log, read while the hub still has them open.
    var onDisk = Directory.EnumerateFiles(hub.DataDir, "*", SearchOption.AllDirectories).Select(f =>
    {
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return Encoding.Latin1.GetString(m.ToArray());
    }).ToList();
    Check(onDisk.Any(t => t.Contains("\"Title\":\"Ramen shoyu\"")), "(controle : la lecture du dossier voit bien les donnees ecrites)");
    Check(!onDisk.Any(t => t.Contains(pc.Token) || t.Contains(phone2.Token) || t.Contains(code)),
        "ni jeton ni code en clair dans le dossier de donnees (base et journal de requetes)");
});

await Scenario("10. Snapshot : etat complet pour un appareil trop ancien", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var ids = Enumerable.Range(1, 7).Select(i => pc.Create(Ramen($"Recette {i}"))).ToList();
    await pc.SyncAsync();
    await phone.SyncAsync(); // the phone is up to date... then goes away for a long time

    pc.Delete(ids[0]);
    pc.Save(ids[1], Ramen("Recette 2", notes: "modifiee pendant l'absence"));
    var added = pc.Create(Ramen("Ajoutee pendant l'absence"));
    await pc.SyncAsync();

    var first = (await phone.Http.GetFromJsonAsync<SnapshotResponse>("/snapshot?limit=3", SimDevice.Wire))!;
    Check(first.Entities.Count == 3 && first.HasMore && first.NextAfterId == first.Entities[^1].EntityId && first.HeadSeq == hub.Store.HeadSeq(),
        "/snapshot pagine (3 par page) et annonce la position du journal");

    var pages = await phone.ResyncFromSnapshotAsync(pageSize: 3);
    Check(pages == 3, "8 entites lues en 3 pages, sans doublon ni oubli");
    Check(phone.State[ids[0]].Deleted, "la suppression faite pendant l'absence arrive par le snapshot (tombale)");
    Check(phone.Get(ids[1])?.Notes == "modifiee pendant l'absence" && phone.Get(added) is not null,
        "la modification et l'ajout aussi");
    Check(phone.Snapshot() == pc.Snapshot() && phone.Cursor == pc.Cursor,
        "apres resynchro, le telephone est identique au PC et son curseur est a jour");

    // Then life goes on through the normal journal.
    phone.Save(ids[2], Ramen("Recette 3", notes: "editee apres resynchro"));
    await phone.SyncAsync();
    await pc.SyncAsync();
    Check(pc.Get(ids[2])?.Notes == "editee apres resynchro" && phone.Snapshot() == pc.Snapshot(),
        "l'appareil resynchronise reprend le cycle normal push/pull");
});

await Scenario("11. Blobs : depot et lecture par empreinte", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");

    var bytes = new byte[300_000];
    new Random(7).NextBytes(bytes);
    var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    var up = await pc.Http.PostAsync($"/media?hash={hash}", new ByteArrayContent(bytes));
    var saved = await up.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire);
    Check(up.StatusCode == HttpStatusCode.Created && saved is { Created: true } && saved.Hash == hash && saved.Size == bytes.Length,
        "depot depuis le PC : 201, empreinte calculee par le hub = celle du client");

    var down = await phone.Http.GetAsync($"/media/{hash}");
    var got = await down.Content.ReadAsByteArrayAsync();
    Check(down.StatusCode == HttpStatusCode.OK && got.AsSpan().SequenceEqual(bytes),
        "lecture depuis le telephone : memes octets, au bit pres");
    Check(down.Headers.CacheControl?.ToString().Contains("immutable") == true && down.Headers.ETag?.Tag == $"\"{hash}\"",
        "reponse marquee immuable (le telephone peut la garder en cache)");

    var range = new HttpRequestMessage(HttpMethod.Get, $"/media/{hash}");
    range.Headers.Range = new RangeHeaderValue(1000, 1999);
    var part = await phone.Http.SendAsync(range);
    var partBytes = await part.Content.ReadAsByteArrayAsync();
    Check(part.StatusCode == HttpStatusCode.PartialContent && partBytes.AsSpan().SequenceEqual(bytes.AsSpan(1000, 1000)),
        "lecture partielle (Range) : reprise d'un telechargement et lecture audio possibles");

    var again = await phone.Http.PostAsync("/media", new ByteArrayContent(bytes));
    var againBody = await again.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire);
    var files = Directory.EnumerateFiles(Path.Combine(hub.DataDir, "blobs"), "*", SearchOption.AllDirectories).ToList();
    Check(again.StatusCode == HttpStatusCode.OK && againBody is { Created: false } && files.Count == 1,
        "meme contenu depose une 2e fois : reconnu, un seul fichier sur le disque");

    var lie = await pc.Http.PostAsync($"/media?hash={new string('0', 64)}", new ByteArrayContent(new byte[] { 1, 2, 3 }));
    Check(lie.StatusCode == HttpStatusCode.BadRequest && !File.Exists(Path.Combine(hub.DataDir, "blobs", "00", new string('0', 64)))
          && Directory.EnumerateFiles(Path.Combine(hub.DataDir, "blobs"), "*", SearchOption.AllDirectories).Count() == 1,
        "contenu qui ne correspond pas a l'empreinte annoncee : refuse, rien n'est stocke");

    Check((await pc.Http.GetAsync("/media/" + new string('b', 64))).StatusCode == HttpStatusCode.NotFound, "empreinte inconnue -> 404");
    // Which contents the hub lacks, in one question (a device stops asking for them, another sends them again).
    var askMissing = await pc.Http.PostAsJsonAsync("/media/missing", new { hashes = new[] { hash, new string('b', 64), "pas-une-empreinte" } });
    var lacks = (await askMissing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("missing").EnumerateArray().Select(e => e.GetString()).ToList();
    Check(askMissing.IsSuccessStatusCode && lacks.SequenceEqual([new string('b', 64)]), $"POST /media/missing : seul le contenu absent est cite [{string.Join(",", lacks)}]");
    Check((await hub.Anonymous().PostAsJsonAsync("/media/missing", new { hashes = new[] { hash } })).StatusCode == HttpStatusCode.Unauthorized,
        "POST /media/missing sans jeton -> 401");
    Check((await pc.Http.GetAsync("/media/..%2Fhub.db")).StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
        "empreinte mal formee (tentative de sortir du dossier) -> refusee");

    var big = await pc.Http.PostAsync("/media", new ByteArrayContent(new byte[3 * 1024 * 1024]));
    Check(big.StatusCode == HttpStatusCode.RequestEntityTooLarge, "blob au-dela de la limite configuree (2 Mo ici) -> 413");

    await hub.RestartAsync();
    var afterRestart = await phone.Http.GetByteArrayAsync($"/media/{hash}");
    Check(afterRestart.AsSpan().SequenceEqual(bytes), "le blob est toujours la apres redemarrage du hub");
});

await Scenario("12. Deuxieme type d'entite : le hub ne connait que des noms et du JSON", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");

    var recipe = pc.Create(Ramen());
    var poem = Guid.NewGuid().ToString();
    pc.SaveAs("Poem", poem, new { Title = "Brume", Text = "Le matin se leve\nsur la riviere", RecueilId = (string?)null });
    await pc.SyncAsync();
    await phone.SyncAsync();

    Check(phone.State[poem].Type == "Poem" && phone.State[poem].PayloadJson!.Contains("riviere") && phone.Get(recipe) is not null,
        "un poeme et une recette voyagent par le meme journal");

    phone.SaveAs("Poem", poem, new { Title = "Brume", Text = "Le matin se leve\nsur la riviere\net s'en va", RecueilId = (string?)null });
    await phone.SyncAsync();
    await pc.SyncAsync();
    Check(pc.State[poem].Rev == 2 && pc.Snapshot() == phone.Snapshot(), "edition du poeme sur le telephone : revision 2, repliques identiques");

    var onlyPoems = (await pc.Http.GetFromJsonAsync<SnapshotResponse>("/snapshot?entity_type=Poem", SimDevice.Wire))!;
    Check(onlyPoems.Entities.Count == 1 && onlyPoems.Entities[0].EntityType == "Poem", "/snapshot?entity_type=Poem ne renvoie que les poemes");

    // Same entity id under two types = two distinct entities.
    var twin = new Mutation(Guid.NewGuid().ToString(), "Recipe", poem, 0, JsonSerializer.SerializeToElement(Ramen("homonyme")), false);
    var res = (await pc.PushRawAsync(new[] { twin })).Results.Single();
    Check(res.Status == MutationStatus.Accepted && res.Rev == 1, "les revisions sont comptees par (type, id), pas par id seul");

    // Accepted types come from configuration, not from the code.
    hub.EntityTypes.Add("JournalEntry");
    await hub.RestartAsync();
    var entry = new Mutation(Guid.NewGuid().ToString(), "JournalEntry", Guid.NewGuid().ToString(), 0, JsonSerializer.SerializeToElement(new { Text = "Aujourd'hui" }), false);
    var film = new Mutation(Guid.NewGuid().ToString(), "Film", Guid.NewGuid().ToString(), 0, JsonSerializer.SerializeToElement(new { Title = "x" }), false);
    var okEntry = (await pc.PushRawAsync(new[] { entry })).Results.Single().Status == MutationStatus.Accepted;
    var koFilm = (await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation> { film }), SimDevice.Wire)).StatusCode == HttpStatusCode.BadRequest;
    Check(okEntry && koFilm, "un type ajoute a la configuration est accepte apres redemarrage ; un type non liste reste refuse");
});

await Scenario("13. Journal de requetes", async hub =>
{
    var pc = await hub.Device("pc");
    pc.Create(Ramen());
    await pc.SyncAsync();
    await hub.Anonymous().GetAsync("/sync/pull?since=0");

    var file = Directory.EnumerateFiles(Path.Combine(hub.DataDir, "logs"), "hub-*.log").SingleOrDefault();
    var lines = file is null ? Array.Empty<string>() : File.ReadAllLines(file);
    Check(lines.Any(l => l.Contains("\tpc\tPOST\t/sync/push\t200\t")), "le push du PC est journalise avec l'appareil et le statut");
    Check(lines.Any(l => l.Contains("\t-\tGET\t/sync/pull?since=0\t401\t")), "l'appel anonyme refuse est journalise (401)");
    Check(lines.Any(l => l.Contains("paired device 'pc'")), "l'appairage est journalise");
});

await Scenario("14. Calcul partage : le hub garde les modeles et la liste, les appareils font le travail", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");

    // What an install puts in DataDir/compute: the model files (fake bytes here; the engine is in the apps).
    var compute = Path.Combine(hub.DataDir, "compute");
    Directory.CreateDirectory(Path.Combine(compute, "models"));
    foreach (var m in new[] { "nomos-webphoto-4x", "autre-4x" })
        File.WriteAllText(Path.Combine(compute, "models", m + ".onnx"), "onnx " + m);
    File.WriteAllText(Path.Combine(compute, "models", "old.param"), "left over from an older engine: not a model");

    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    async Task<HttpResponseMessage> Post(SimDevice d, string url, object body) => await d.Http.PostAsJsonAsync(url, body, SimDevice.Wire);

    var board = Json(await pc.Http.GetAsync("/compute"));
    var names = board.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()).ToList();
    Check(names.SequenceEqual(new[] { "nomos-webphoto-4x", "autre-4x", "flux-kontext" }) && board.GetProperty("models")[0].GetProperty("label").GetString() == "NomosWebPhoto",
        "les modeles du hub sont listes (fichiers .onnx, le connu d'abord, avec son nom lisible), puis Kontext (fait par un PC)");

    var manifest = Json(await pc.Http.GetAsync("/compute/manifest"));
    var file = manifest.GetProperty("models")[0].GetProperty("files")[0];
    var served = await pc.Http.GetByteArrayAsync("/compute/files/" + file.GetProperty("hash").GetString());
    Check(file.GetProperty("path").GetString() == "nomos-webphoto-4x.onnx" && Encoding.UTF8.GetString(served) == "onnx nomos-webphoto-4x",
        "manifeste : le fichier du modele, servi par son empreinte, identique");
    Check((await pc.Http.GetAsync("/compute/files/" + new string('c', 64))).StatusCode == HttpStatusCode.NotFound,
        "fichier hors catalogue -> 404 (le hub ne sert que ses modeles)");

    // The phone sends a photo and asks for it to be upscaled.
    var photo = Encoding.UTF8.GetBytes("pretend this is a webp");
    var sent = (await (await phone.Http.PostAsync("/media", new ByteArrayContent(photo))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!;
    Check((await Post(phone, "/compute/jobs", new { model = "nope", input_hash = sent.Hash, input_name = "photo.webp" })).StatusCode == HttpStatusCode.BadRequest
          && (await Post(phone, "/compute/jobs", new { model = "nomos-webphoto-4x", input_hash = sent.Hash, input_name = "photo.gif" })).StatusCode == HttpStatusCode.BadRequest
          && (await Post(phone, "/compute/jobs", new { model = "nomos-webphoto-4x", input_hash = new string('d', 64), input_name = "photo.webp" })).StatusCode == HttpStatusCode.BadRequest,
        "demande refusee : modele inconnu, format non pris en charge, image jamais envoyee");
    var added = await Post(phone, "/compute/jobs", new { input_hash = sent.Hash, input_name = "C:\\Photos\\photo.webp" });
    var job = Json(added);
    var jobId = job.GetProperty("id").GetString()!;
    Check(added.StatusCode == HttpStatusCode.Created && job.GetProperty("status").GetString() == "queued" && job.GetProperty("input_name").GetString() == "photo.webp"
          && job.GetProperty("model").GetString() == "nomos-webphoto-4x",
        "demande sans modele precise : le modele unique est pris ; en attente, seul le nom du fichier est garde");

    Check((await Post(phone, "/compute/claim", new { name = "Telephone", rid = "android", models = Array.Empty<string>() })).StatusCode == HttpStatusCode.NoContent,
        "le telephone ne sait rien faire tourner : rien pour lui");
    Check((await Post(pc, "/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "autre-4x" } })).StatusCode == HttpStatusCode.NoContent,
        "un appareil sans ce modele ne recoit pas le travail");
    var claimed = await Post(pc, "/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x", "autre-4x" } });
    var held = Json(claimed);
    Check(claimed.StatusCode == HttpStatusCode.OK && held.GetProperty("id").GetString() == jobId && held.GetProperty("status").GetString() == "running"
          && held.GetProperty("worker_name").GetString() == "LOHAN",
        "le PC qui sait le faire le recoit, marque en cours chez lui");
    Check((await Post(phone, "/compute/claim", new { name = "Telephone", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } })).StatusCode == HttpStatusCode.NoContent,
        "un travail en cours n'est pas donne a un autre appareil");
    var again = await Post(pc, "/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } });
    Check(again.StatusCode == HttpStatusCode.OK && Json(again).GetProperty("id").GetString() == jobId,
        "le PC qui redemande alors qu'il tenait un travail l'avait lache (appli redemarree) : il le recupere tout de suite, sans attendre 15 min");

    var result = Encoding.UTF8.GetBytes("pretend this is a bigger png");
    var up = (await (await pc.Http.PostAsync("/media", new ByteArrayContent(result))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!;
    Check((await Post(phone, $"/compute/jobs/{jobId}/complete", new { result_hash = up.Hash, seconds = 1.0 })).StatusCode == HttpStatusCode.Conflict,
        "un autre appareil ne peut pas rendre le travail du PC");
    var done = Json(await Post(pc, $"/compute/jobs/{jobId}/complete", new { result_hash = up.Hash, seconds = 4.7 }));
    var fetched = await phone.Http.GetByteArrayAsync("/media/" + done.GetProperty("result_hash").GetString());
    Check(done.GetProperty("status").GetString() == "done" && done.GetProperty("result_name").GetString() == "photo-x4.png"
          && fetched.AsSpan().SequenceEqual(result),
        "resultat rendu par le PC : garde sur le hub, le telephone le recupere quand il veut");

    // A failure, a retry, a removal.
    var second = Json(await Post(phone, "/compute/jobs", new { model = "autre-4x", input_hash = sent.Hash, input_name = "photo.webp" })).GetProperty("id").GetString()!;
    await Post(pc, "/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "autre-4x" } });
    var failed = Json(await Post(pc, $"/compute/jobs/{second}/fail", new { error = "vkCreateDevice failed" }));
    var retried = (await phone.Http.PostAsync($"/compute/jobs/{second}/retry", null)).StatusCode;
    var removed = (await phone.Http.DeleteAsync($"/compute/jobs/{second}")).StatusCode;
    var left = Json(await pc.Http.GetAsync("/compute")).GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("id").GetString()).ToList();
    Check(failed.GetProperty("error").GetString() == "vkCreateDevice failed" && retried == HttpStatusCode.OK && removed == HttpStatusCode.OK
          && left.SequenceEqual(new[] { jobId }),
        "echec garde avec son message, relance possible, retrait de la liste");

    var workersNow = Json(await phone.Http.GetAsync("/compute")).GetProperty("workers").EnumerateArray().Select(w => w.GetProperty("name").GetString()).ToList();
    Check(workersNow.SequenceEqual(new[] { "LOHAN", "Telephone" }), "la liste montre les appareils presents qui demandent du travail");

    // A job held when the hub stops goes back to the queue.
    var third = Json(await Post(phone, "/compute/jobs", new { model = "nomos-webphoto-4x", input_hash = sent.Hash, input_name = "photo.webp" })).GetProperty("id").GetString()!;
    await Post(pc, "/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } });
    await hub.RestartAsync();
    var after = Json(await pc.Http.GetAsync("/compute")).GetProperty("jobs").EnumerateArray().First(j => j.GetProperty("id").GetString() == third);
    Check(after.GetProperty("status").GetString() == "queued", "redemarrage du hub : un travail en cours repart en attente");

    // The hub defers to a stronger device that is around.
    var seen = new ComputeWorkers();
    seen.Saw("pc", "LOHAN", "win-x64", new[] { "nomos-webphoto-4x" });
    Check(seen.OtherCanRun("nomos-webphoto-4x", HubStore.HubDevice) && !seen.OtherCanRun("autre-4x", HubStore.HubDevice)
          && !seen.OtherCanRun("nomos-webphoto-4x", "pc"),
        "le hub laisse un modele au PC present qui sait le faire tourner, et le fait lui-meme sinon");
});

await Scenario("15. Apercus des photos : le hub fait une petite image a la demande", async hub =>
{
    var phone = await hub.Device("phone");
    async Task<string> Upload(byte[] data)
    {
        var r = await phone.Http.PostAsync("/media", new ByteArrayContent(data));
        return (await r.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    }

    var notPicture = await Upload(Encoding.UTF8.GetBytes("pas une image"));
    var refused = await phone.Http.GetAsync($"/media/{notPicture}/thumb");
    Check(refused.StatusCode == HttpStatusCode.UnsupportedMediaType, "fichier qui n'est pas une image -> 415");
    Check((await phone.Http.GetAsync($"/media/{new string('c', 64)}/thumb")).StatusCode == HttpStatusCode.NotFound, "apercu d'un fichier inconnu -> 404");
    Check((await phone.Http.GetAsync($"/media/{notPicture}/play")).StatusCode == HttpStatusCode.UnsupportedMediaType, "copie lisible d'un fichier qui n'est pas une video -> 415");
    Check((await phone.Http.GetAsync($"/media/{new string('c', 64)}/play")).StatusCode == HttpStatusCode.NotFound, "copie lisible d'un fichier inconnu -> 404");

    // A real picture, when ffmpeg is around to draw one (and to shrink it, if vipsthumbnail is absent).
    var ffmpeg = Environment.GetEnvironmentVariable("AKASHIC_HUB_FFMPEG");
    if (string.IsNullOrEmpty(ffmpeg)) { Console.WriteLine("    (AKASHIC_HUB_FFMPEG absent : apercu d'une vraie photo non verifie)"); return; }
    var jpg = Path.Combine(hub.DataDir, "grande.jpg");
    var draw = Process.Start(new ProcessStartInfo(ffmpeg, $"-v error -y -f lavfi -i testsrc=size=2400x1600 -frames:v 1 \"{jpg}\"") { UseShellExecute = false })!;
    await draw.WaitForExitAsync();
    var original = await File.ReadAllBytesAsync(jpg);
    var hash = await Upload(original);
    var t = await phone.Http.GetAsync($"/media/{hash}/thumb");
    var thumb = await t.Content.ReadAsByteArrayAsync();
    Check(t.StatusCode == HttpStatusCode.OK && t.Content.Headers.ContentType?.MediaType == "image/jpeg" && thumb.Length > 1000 && thumb.Length < original.Length / 3,
        $"apercu JPEG bien plus leger que l'original ({thumb.Length / 1024} Ko contre {original.Length / 1024} Ko)");
    var again = await phone.Http.GetByteArrayAsync($"/media/{hash}/thumb");
    Check(again.AsSpan().SequenceEqual(thumb) && File.Exists(Path.Combine(hub.DataDir, "thumbs", hash[..2], hash + ".jpg")),
        "garde sur le disque du hub : la 2e demande renvoie le meme apercu sans le refaire");

    // A video in HEVC 10 bits (like an iPhone .mov): the hub answers 202, then serves an H.264 copy.
    var mov = Path.Combine(hub.DataDir, "clip.mov");
    var make = Process.Start(new ProcessStartInfo(ffmpeg, $"-v error -y -f lavfi -i testsrc=size=640x360:rate=25 -t 2 -c:v libx265 -pix_fmt yuv420p10le \"{mov}\"") { UseShellExecute = false })!;
    await make.WaitForExitAsync();
    if (make.ExitCode != 0) { Console.WriteLine("    (pas de libx265 : copie lisible d'une video non verifiee)"); return; }
    var video = await Upload(await File.ReadAllBytesAsync(mov));
    var first = await phone.Http.GetAsync($"/media/{video}/play");
    Check(first.StatusCode == HttpStatusCode.Accepted, "video HEVC 10 bits : le hub prepare une copie (202)");
    HttpResponseMessage play = first;
    for (var i = 0; i < 120 && play.StatusCode == HttpStatusCode.Accepted; i++) { await Task.Delay(500); play = await phone.Http.GetAsync($"/media/{video}/play"); }
    var copy = await play.Content.ReadAsByteArrayAsync();
    Check(play.StatusCode == HttpStatusCode.OK && play.Content.Headers.ContentType?.MediaType == "video/mp4" && copy.Length > 1000
        && File.Exists(Path.Combine(hub.DataDir, "playable", video[..2], video + ".mp4")), $"puis la copie MP4 ({copy.Length / 1024} Ko), gardee sur le disque");
});

await Scenario("16. Agrandir une image de l'app : le resultat se range a cote de l'original", async hub =>
{
    hub.EntityTypes.AddRange(["MediaFile", "Photo", "PhotoAlbum", "CanvasElement"]);
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var models = Path.Combine(hub.DataDir, "compute", "models");
    Directory.CreateDirectory(models);
    File.WriteAllText(Path.Combine(models, "nomos-webphoto-4x.onnx"), "fake model");

    byte[] Picture(SkiaSharp.SKEncodedImageFormat format, int side)
    {
        using var bmp = new SkiaSharp.SKBitmap(side, side);
        bmp.Erase(SkiaSharp.SKColors.Coral);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        return img.Encode(format, 90).ToArray();
    }
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    async Task<string> Upload(SimDevice d, byte[] bytes) =>
        (await (await d.Http.PostAsync("/media", new ByteArrayContent(bytes))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    Mutation Row(string type, string id, object payload) =>
        new(Guid.NewGuid().ToString(), type, id, 0, JsonSerializer.SerializeToElement(payload), false);

    // The PC has an Archives photo (in an album) and a picture on a canvas, both synchronised.
    var original = Picture(SkiaSharp.SKEncodedImageFormat.Jpeg, 16);
    var originalHash = await Upload(pc, original);
    var album = Guid.NewGuid().ToString();
    var photo = Guid.NewGuid().ToString();
    var element = Guid.NewGuid().ToString();
    await pc.PushRawAsync([
        Row("PhotoAlbum", album, new { Name = "Plage", CreatedAt = "2026-11-20T10:00:00.0000000" }),
        Row("MediaFile", Guid.NewGuid().ToString(), new { Path = "media/archive/plage.jpg", Hash = originalHash, Size = original.Length }),
        Row("Photo", photo, new { ImagePath = @"media\archive\plage.jpg", Title = "Plage", Description = "", TakenDate = (string?)null, Tags = "", IsFavorite = 0, AlbumId = album, ImportedAt = "2026-11-20T10:00:00.0000000" }),
        Row("CanvasElement", element, new { ProjectId = "proj", Type = 1, X = 100.0, Y = 50.0, TextContent = (string?)null, ImagePath = @"media\archive\plage.jpg", ObservationId = (string?)null, Width = 300.0, Height = 200.0 }),
    ]);

    // The phone asks for that photo to be upscaled: the hub takes the original from its own copy.
    var bad = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = Guid.NewGuid().ToString() }, SimDevice.Wire);
    var wrongKind = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Recipe", entity_id = photo }, SimDevice.Wire);
    Check(bad.StatusCode == HttpStatusCode.UnprocessableEntity && Json(bad).GetProperty("error").GetString()!.Contains("synchronise")
          && wrongKind.StatusCode == HttpStatusCode.BadRequest,
        "image inconnue du hub -> 422 avec un message clair ; type sans image -> 400");
    var asked = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = photo }, SimDevice.Wire);
    var job = Json(asked);
    Check(asked.StatusCode == HttpStatusCode.Created && job.GetProperty("input_hash").GetString() == originalHash
          && job.GetProperty("input_name").GetString() == "plage.jpg" && job.GetProperty("attach_type").GetString() == "Photo",
        "demande depuis l'app : l'original est pris sur le hub, sans nouvel envoi");

    // The PC does it and sends a (pretend) result back.
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire);
    var resultHash = await Upload(pc, Picture(SkiaSharp.SKEncodedImageFormat.Png, 64));
    var done = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{job.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 9.5 }, SimDevice.Wire));
    Check(done.GetProperty("attached_path").GetString() == @"media\archive\plage-x4.jpg" && done.GetProperty("attach_error").ValueKind == JsonValueKind.Null,
        "resultat range : meme dossier, meme style de chemin, nom en -x4.jpg");

    // What every device then receives.
    var photos = hub.Store.Snapshot("Photo", null, null, 50).Entities.Where(e => !e.Deleted).ToList();
    var added = photos.Single(e => e.EntityId != photo).Payload!.Value;
    Check(photos.Count == 2 && added.GetProperty("AlbumId").GetString() == album && added.GetProperty("Title").GetString() == "Plage"
          && added.GetProperty("ImagePath").GetString() == @"media\archive\plage-x4.jpg" && added.GetProperty("ImportedAt").GetString() != "2026-11-20T10:00:00.0000000",
        "une 2e photo dans le meme album, l'original intact");
    Check(added.TryGetProperty("VersionOfId", out var versionOf) && versionOf.GetString() == photo,
        "la copie x4 est liee a sa photo d'origine (VersionOfId = son identifiant de synchro)");
    var file = hub.Store.Snapshot("MediaFile", null, null, 50).Entities.Select(e => e.Payload!.Value)
        .Single(p => p.GetProperty("Path").GetString() == "media/archive/plage-x4.jpg");
    var jpeg = await phone.Http.GetByteArrayAsync("/media/" + file.GetProperty("Hash").GetString());
    Check(jpeg.Length > 0 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 && file.GetProperty("Size").GetInt64() == jpeg.Length,
        "son fichier est liste et sur le hub, en JPEG");

    // Upscaling the copy again is refused: it would add next to nothing.
    var copyId = hub.Store.Snapshot("Photo", null, null, 50).Entities.Single(e => !e.Deleted && e.EntityId != photo).EntityId;
    var twice = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = copyId }, SimDevice.Wire);
    Check(twice.StatusCode == HttpStatusCode.UnprocessableEntity && Json(twice).GetProperty("error").GetString()!.Contains("déjà agrandie"),
        "agrandir une image deja agrandie : refuse avec un message clair");

    // An edited picture (apps' editor: "<root>.edit-<hex>.jpg"): its copy is named after the first name, never as an edit.
    var edited = Picture(SkiaSharp.SKEncodedImageFormat.Jpeg, 16);
    var editedHash = await Upload(pc, edited);
    var editedPhoto = Guid.NewGuid().ToString();
    await pc.PushRawAsync([
        Row("MediaFile", Guid.NewGuid().ToString(), new { Path = "media/archive/mer.heic.edit-1a2b3c4d.jpg", Hash = editedHash, Size = edited.Length }),
        Row("Photo", editedPhoto, new { ImagePath = @"media\archive\mer.heic.edit-1a2b3c4d.jpg", Title = "Mer", Description = "", TakenDate = (string?)null, Tags = "", IsFavorite = 0, AlbumId = album, ImportedAt = "2026-11-21T10:00:00.0000000" }),
    ]);
    var fromEdit = Json(await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = editedPhoto }, SimDevice.Wire));
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire);
    var editDone = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{fromEdit.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 9.5 }, SimDevice.Wire));
    Check(editDone.GetProperty("attached_path").GetString() == @"media\archive\mer-x4.jpg",
        "copie agrandie d'une image modifiee : nommee d'apres son premier nom (mer-x4.jpg), sans marque de modification");
    // A picture on a canvas: the copy goes beside it.
    var again = Json(await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "CanvasElement", entity_id = element }, SimDevice.Wire));
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire);
    var second = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{again.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 9.5 }, SimDevice.Wire));
    var copy = hub.Store.Snapshot("CanvasElement", null, null, 50).Entities.Where(e => e.EntityId != element).Single().Payload!.Value;
    Check(second.GetProperty("attached_path").GetString() == @"media\archive\plage-x4-2.jpg" && copy.GetProperty("X").GetDouble() == 424
          && copy.GetProperty("ProjectId").GetString() == "proj" && copy.GetProperty("Width").GetDouble() == 300,
        "image d'un canevas : la copie se pose a cote (meme projet, meme taille), sans ecraser le -x4 deja la");

    // The original went to the bin while the ×4 was being made: the copy arrives in use, not in the bin.
    var binned = Guid.NewGuid().ToString();
    await pc.PushRawAsync([
        Row("MediaFile", Guid.NewGuid().ToString(), new { Path = "media/archive/dune.jpg", Hash = originalHash, Size = original.Length }),
        Row("Photo", binned, new { ImagePath = @"media\archive\dune.jpg", Title = "Dune", Description = "", TakenDate = (string?)null, Tags = "", IsFavorite = 0, AlbumId = album, ImportedAt = "2026-11-22T10:00:00.0000000", DeletedAt = "2026-12-10T09:00:00" }),
    ]);
    var fromBin = Json(await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = binned }, SimDevice.Wire));
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire);
    var binDone = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{fromBin.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 9.5 }, SimDevice.Wire));
    var dune = hub.Store.Snapshot("Photo", null, null, 50).Entities.Where(e => !e.Deleted).Select(e => e.Payload!.Value)
        .Single(p => p.GetProperty("ImagePath").GetString() == @"media\archive\dune-x4.jpg");
    Check(binDone.GetProperty("attached_path").GetString() == @"media\archive\dune-x4.jpg"
          && dune.GetProperty("DeletedAt").ValueKind == JsonValueKind.Null && dune.GetProperty("VersionOfId").GetString() == binned,
        "x4 d'une photo mise a la corbeille entre-temps : la copie arrive hors de la corbeille, liee a son original");
});

await Scenario("17. Images agrandies depuis l'outil : rangees dans l'album Agrandies des Archives", async hub =>
{
    hub.EntityTypes.AddRange(["MediaFile", "Photo", "PhotoAlbum"]);
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var models = Path.Combine(hub.DataDir, "compute", "models");
    Directory.CreateDirectory(models);
    File.WriteAllText(Path.Combine(models, "nomos-webphoto-4x.onnx"), "fake model");

    byte[] Picture(SkiaSharp.SKEncodedImageFormat format, int side, SkiaSharp.SKColor color)
    {
        using var bmp = new SkiaSharp.SKBitmap(side, side);
        bmp.Erase(color);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        return img.Encode(format, 90).ToArray();
    }
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    async Task<string> Upload(byte[] bytes) =>
        (await (await pc.Http.PostAsync("/media", new ByteArrayContent(bytes))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    async Task<JsonElement> Run(string name, SkiaSharp.SKColor color)
    {
        var input = await Upload(Picture(SkiaSharp.SKEncodedImageFormat.Jpeg, 8, color));
        var job = Json(await pc.Http.PostAsJsonAsync("/compute/jobs", new { input_hash = input, input_name = name }, SimDevice.Wire));
        await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire);
        var result = await Upload(Picture(SkiaSharp.SKEncodedImageFormat.Png, 32, color));
        return Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{job.GetProperty("id").GetString()}/complete", new { result_hash = result, seconds = 5.0 }, SimDevice.Wire));
    }
    List<JsonElement> Live(string type) => hub.Store.Snapshot(type, null, null, 100).Entities.Where(e => !e.Deleted).Select(e => e.Payload!.Value).ToList();

    var first = await Run("vacances.webp", SkiaSharp.SKColors.Teal);
    var second = await Run("chat.png", SkiaSharp.SKColors.Gold);
    var albums = hub.Store.Snapshot("PhotoAlbum", null, null, 10).Entities.Where(e => !e.Deleted).ToList();
    var photos = Live("Photo");
    Check(albums.Count == 1 && albums[0].Payload!.Value.GetProperty("Name").GetString() == "Agrandies"
          && photos.Count == 2 && photos.All(p => p.GetProperty("AlbumId").GetString() == albums[0].EntityId)
          && photos.Select(p => p.GetProperty("Title").GetString()).OrderBy(t => t).SequenceEqual(new[] { "chat", "vacances" }),
        "deux images de l'outil : un seul album Agrandies, une photo chacune, avec leur nom");
    var path = first.GetProperty("attached_path").GetString()!;
    var listed = Live("MediaFile").Single(f => f.GetProperty("Path").GetString() == path.Replace('\\', '/'));
    var bytes = await pc.Http.GetByteArrayAsync("/media/" + listed.GetProperty("Hash").GetString());
    Check(path.StartsWith(@"media\archive\") && path.EndsWith(".jpg") && bytes[0] == 0xFF && bytes[1] == 0xD8,
        "photo rangee avec les autres photos d'Archives, en JPEG, fichier liste et present");

    // Results made before the album existed: placed in it once, at the hub's start (one per image).
    var older = await Run("ancienne.webp", SkiaSharp.SKColors.Plum);
    var oldId = older.GetProperty("id").GetString()!;
    var photoOfOld = Live("Photo").Single(p => p.GetProperty("Title").GetString() == "ancienne");
    await pc.PushRawAsync([new Mutation(Guid.NewGuid().ToString(), "Photo",
        hub.Store.Snapshot("Photo", null, null, 100).Entities.Single(e => e.Payload?.GetProperty("Title").GetString() == "ancienne").EntityId,
        1, null, true)]);
    using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(hub.DataDir, "compute.db")}"))
    {
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE cp_job SET attached_path = NULL, attach_error = NULL WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", oldId);
        cmd.ExecuteNonQuery();
    }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    await hub.RestartAsync();
    string? placed = null;
    for (var i = 0; i < 50 && placed is null; i++)
    {
        await Task.Delay(100);
        placed = Json(await pc.Http.GetAsync("/compute")).GetProperty("jobs").EnumerateArray()
            .First(j => j.GetProperty("id").GetString() == oldId).GetProperty("attached_path").GetString();
    }
    Check(placed is not null && Live("Photo").Count(p => p.GetProperty("Title").GetString() == "ancienne") == 1 && Live("PhotoAlbum").Count == 1,
        "resultat d'avant l'album : range une fois au demarrage du hub, dans le meme album");
});

await Scenario("18. Modifier par IA : le resultat devient une modification de la meme image", async hub =>
{
    hub.EntityTypes.AddRange(["MediaFile", "Photo", "PhotoAlbum", "RefImage"]);
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var models = Path.Combine(hub.DataDir, "compute", "models");
    Directory.CreateDirectory(models);
    File.WriteAllText(Path.Combine(models, "nomos-webphoto-4x.onnx"), "fake model");

    byte[] Picture(SkiaSharp.SKEncodedImageFormat format, int w, int h)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h);
        bmp.Erase(SkiaSharp.SKColors.SkyBlue);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        return img.Encode(format, 90).ToArray();
    }
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    async Task<string> Upload(SimDevice d, byte[] bytes) =>
        (await (await d.Http.PostAsync("/media", new ByteArrayContent(bytes))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    Mutation Row(string type, string id, object payload) =>
        new(Guid.NewGuid().ToString(), type, id, 0, JsonSerializer.SerializeToElement(payload), false);

    var original = Picture(SkiaSharp.SKEncodedImageFormat.Jpeg, 20, 30);
    var originalHash = await Upload(pc, original);
    var photo = Guid.NewGuid().ToString();
    var refImage = Guid.NewGuid().ToString();
    await pc.PushRawAsync([
        Row("MediaFile", Guid.NewGuid().ToString(), new { Path = "media/archive/piscine-x4.jpg", Hash = originalHash, Size = original.Length }),
        Row("Photo", photo, new { ImagePath = @"media\archive\piscine-x4.jpg", Title = "Piscine", Description = "", TakenDate = (string?)null, Tags = "", IsFavorite = 0, AlbumId = (string?)null, ImportedAt = "2026-11-27T10:00:00.0000000" }),
        Row("RefImage", refImage, new { ImagePath = "media/references/pose.jpg.edit-0badf00d.jpg", Title = "Pose", Width = 20, Height = 30, CreatedAt = "2026-11-27T10:00:00.0000000" }),
        Row("MediaFile", Guid.NewGuid().ToString(), new { Path = "media/references/pose.jpg.edit-0badf00d.jpg", Hash = originalHash, Size = original.Length }),
    ]);

    // Bad requests: no sentence, unknown mask, unknown kind.
    var noPrompt = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = photo, kind = "edit", prompt = "  " }, SimDevice.Wire);
    var badMask = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = photo, kind = "edit", prompt = "add a banana", mask_hash = new string('e', 64) }, SimDevice.Wire);
    var badKind = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = photo, kind = "paint" }, SimDevice.Wire);
    var badHide = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "Photo", entity_id = photo, kind = "edit", prompt = "add a banana", hide_hash = new string('d', 64) }, SimDevice.Wire);
    Check(noPrompt.StatusCode == HttpStatusCode.BadRequest && badMask.StatusCode == HttpStatusCode.BadRequest && badKind.StatusCode == HttpStatusCode.BadRequest
          && badHide.StatusCode == HttpStatusCode.BadRequest,
        "demande IA sans phrase, avec un masque inconnu, un cache inconnu ou d'un type inconnu : 400");

    // An edit with a mask, asked from the phone. An upscaled picture can be edited (only upscaling it again is refused).
    var maskHash = await Upload(phone, Picture(SkiaSharp.SKEncodedImageFormat.Png, 10, 15));
    var asked = await phone.Http.PostAsJsonAsync("/compute/jobs/from", new
    {
        entity_type = "Photo", entity_id = photo, kind = "edit", prompt = "A ripe banana held firmly in her hand", mask_hash = maskHash, mask_text = "hand", erase = false,
        hide_hash = maskHash,
    }, SimDevice.Wire);
    var job = Json(asked);
    var p = JsonDocument.Parse(job.GetProperty("params").GetString()!).RootElement;
    Check(asked.StatusCode == HttpStatusCode.Created && job.GetProperty("model").GetString() == "flux-kontext" && job.GetProperty("kind").GetString() == "edit"
          && p.GetProperty("prompt").GetString() == "A ripe banana held firmly in her hand" && p.GetProperty("mask_hash").GetString() == maskHash
          && p.GetProperty("mask_text").GetString() == "hand" && !p.GetProperty("erase").GetBoolean()
          && p.GetProperty("hide_hash").GetString() == maskHash,
        "demande IA acceptee : modele flux-kontext, phrase, masque, mots, choix d'effacement et cache gardes");

    // Only a device that runs Kontext gets it; the hub never takes it.
    Check((await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x" } }, SimDevice.Wire)).StatusCode == HttpStatusCode.NoContent,
        "un appareil sans Kontext ne recoit pas la demande IA");
    var claimed = await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "nomos-webphoto-4x", "flux-kontext" } }, SimDevice.Wire);
    var board = Json(await phone.Http.GetAsync("/compute"));
    var kontext = board.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "flux-kontext");
    Check(claimed.StatusCode == HttpStatusCode.OK && kontext.GetProperty("runners").EnumerateArray().Any(r => r.GetString() == "LOHAN"),
        "le PC avec Kontext la prend, et le tableau dit qui sait la faire");

    var resultHash = await Upload(pc, Picture(SkiaSharp.SKEncodedImageFormat.Png, 40, 60));
    var done = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{job.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 80.0 }, SimDevice.Wire));
    var path = done.GetProperty("attached_path").GetString()!;
    Check(System.Text.RegularExpressions.Regex.IsMatch(path, @"^media\\archive\\piscine-x4\.jpg\.edit-[0-9a-f]{8}\.jpg$") && done.GetProperty("attach_error").ValueKind == JsonValueKind.Null,
        "resultat pose comme une modification : <nom>.edit-<8 hex>.jpg a cote de l'original");
    var photos = hub.Store.Snapshot("Photo", null, null, 50).Entities.Where(e => !e.Deleted).ToList();
    var row = photos.Single();
    Check(row.EntityId == photo && row.Payload!.Value.GetProperty("ImagePath").GetString() == path && row.Rev == 2
          && row.Payload.Value.GetProperty("Title").GetString() == "Piscine",
        "la meme photo pointe vers la version modifiee (pas de nouvelle photo, le reste de la ligne intact)");
    var file = hub.Store.Snapshot("MediaFile", null, null, 50).Entities.Select(e => e.Payload!.Value)
        .Single(f => f.GetProperty("Path").GetString() == path.Replace('\\', '/'));
    var jpeg = await phone.Http.GetByteArrayAsync("/media/" + file.GetProperty("Hash").GetString());
    Check(jpeg[0] == 0xFF && jpeg[1] == 0xD8 && hub.Store.FileHash("media/archive/piscine-x4.jpg") == originalHash,
        "le fichier modifie est sur le hub en JPEG, l'original reste liste (« Revenir a l'original » possible)");

    // A restore of an already edited reference picture: same root name, new size written in the row.
    var restore = Json(await phone.Http.PostAsJsonAsync("/compute/jobs/from", new { entity_type = "RefImage", entity_id = refImage, kind = "restore" }, SimDevice.Wire));
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "flux-kontext" } }, SimDevice.Wire);
    var restored = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{restore.GetProperty("id").GetString()}/complete", new { result_hash = resultHash, seconds = 90.0 }, SimDevice.Wire));
    var refRow = hub.Store.Snapshot("RefImage", null, null, 50).Entities.Single(e => e.EntityId == refImage).Payload!.Value;
    Check(System.Text.RegularExpressions.Regex.IsMatch(restored.GetProperty("attached_path").GetString()!, @"^media/references/pose\.jpg\.edit-[0-9a-f]{8}\.from-0badf00d\.jpg$")
          && restore.GetProperty("params").ValueKind == JsonValueKind.Null
          && refRow.GetProperty("Width").GetInt32() == 40 && refRow.GetProperty("Height").GetInt32() == 60,
        "restauration d'une image deja modifiee : nommee d'apres son premier nom, nouvelle taille dans la ligne");

    // Several tries: the versions wait for a choice; the chosen one is posed as an edit OF THE EDIT (".from-<its hex>").
    var firstHex = System.Text.RegularExpressions.Regex.Match(path, @"\.edit-([0-9a-f]{8})\.jpg$").Groups[1].Value;
    var tries = Json(await phone.Http.PostAsJsonAsync("/compute/jobs/from", new
    {
        entity_type = "Photo", entity_id = photo, kind = "edit", prompt = "Make the water darker", tries = 3,
    }, SimDevice.Wire));
    Check(JsonDocument.Parse(tries.GetProperty("params").GetString()!).RootElement.GetProperty("tries").GetInt32() == 3
          && tries.GetProperty("input_hash").GetString() == file.GetProperty("Hash").GetString(),
        "demande IA en 3 essais : le nombre est garde, et c'est la version modifiee qui sert d'entree");
    await pc.Http.PostAsJsonAsync("/compute/claim", new { name = "LOHAN", rid = "win-x64", models = new[] { "flux-kontext" } }, SimDevice.Wire);
    var versions = new List<string>();
    foreach (var side in new[] { 50, 52, 54 }) versions.Add(await Upload(pc, Picture(SkiaSharp.SKEncodedImageFormat.Png, side, side + 10)));
    var three = Json(await pc.Http.PostAsJsonAsync($"/compute/jobs/{tries.GetProperty("id").GetString()}/complete",
        new { result_hash = versions[0], result_hashes = versions, seconds = 240.0 }, SimDevice.Wire));
    var still = hub.Store.Snapshot("Photo", null, null, 50).Entities.Single(e => e.EntityId == photo).Payload!.Value.GetProperty("ImagePath").GetString();
    Check(three.GetProperty("attached_path").ValueKind == JsonValueKind.Null && still == path
          && JsonSerializer.Deserialize<List<string>>(three.GetProperty("results").GetString()!)!.SequenceEqual(versions),
        "3 versions rendues : gardees dans la demande, l'image n'est pas encore remplacee");
    var wrong = await phone.Http.PostAsJsonAsync($"/compute/jobs/{tries.GetProperty("id").GetString()}/choose", new { result_hash = resultHash }, SimDevice.Wire);
    var chose = await phone.Http.PostAsJsonAsync($"/compute/jobs/{tries.GetProperty("id").GetString()}/choose", new { result_hash = versions[1] }, SimDevice.Wire);
    var chosen = Json(chose);
    var again2 = await phone.Http.PostAsJsonAsync($"/compute/jobs/{tries.GetProperty("id").GetString()}/choose", new { result_hash = versions[2] }, SimDevice.Wire);
    var newPath = chosen.GetProperty("attached_path").GetString()!;
    Check(wrong.StatusCode == HttpStatusCode.BadRequest && chose.StatusCode == HttpStatusCode.OK && again2.StatusCode == HttpStatusCode.Conflict
          && chosen.GetProperty("result_hash").GetString() == versions[1],
        "choix : une version de la liste seulement, une seule fois ; la version choisie devient le resultat");
    Check(System.Text.RegularExpressions.Regex.IsMatch(newPath, @"^media\\archive\\piscine-x4\.jpg\.edit-[0-9a-f]{8}\.from-" + firstHex + @"\.jpg$")
          && hub.Store.Snapshot("Photo", null, null, 50).Entities.Single(e => e.EntityId == photo).Payload!.Value.GetProperty("ImagePath").GetString() == newPath,
        "la version choisie est posee comme modification de la modification (.from-<8 hex precedents>) : retour d'une etape possible");
});

await Scenario("16. Ecran Serveur : place, sauvegarde, appareils, travaux", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    hub.EntityTypes.Add("MediaFile");
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    JsonElement File(string path, long size) => JsonSerializer.SerializeToElement(new { Path = path, Hash = new string('a', 64), Size = size });
    var push = new PushRequest(null, new List<Mutation>
    {
        new(Guid.NewGuid().ToString(), "MediaFile", "1", 0, File("music\\Album\\a.mp3", 5_000_000), false),
        new(Guid.NewGuid().ToString(), "MediaFile", "2", 0, File("music/Album/b.mp3", 3_000_000), false),
        new(Guid.NewGuid().ToString(), "MediaFile", "3", 0, File("media\\archive\\x.heic", 2_000_000), false),
        new(Guid.NewGuid().ToString(), "MediaFile", "4", 0, File("books\\livre.epub", 700_000), false),
    });
    await pc.Http.PostAsJsonAsync("/sync/push", push, SimDevice.Wire);

    // No backup has ever run: the screen says so rather than inventing a state.
    var before = Json(await phone.Http.GetAsync("/server"));
    Check(before.GetProperty("backup").GetProperty("state").GetString() == "unknown", "aucune sauvegarde connue -> etat 'unknown'");

    var storage = before.GetProperty("storage").EnumerateArray().ToDictionary(k => k.GetProperty("kind").GetString()!, k => k.GetProperty("bytes").GetInt64());
    Check(storage.GetValueOrDefault("music") == 8_000_000 && storage.GetValueOrDefault("photos") == 2_000_000 && storage.GetValueOrDefault("books") == 700_000,
        "place par categorie, d'apres le catalogue (musique, photos, livres ; chemins PC ou telephone)");
    var disk = before.GetProperty("disk");
    Check(disk.GetProperty("total").GetInt64() > 0 && disk.GetProperty("free").GetInt64() > 0, "disque du hub : taille et place libre");
    var devices = before.GetProperty("devices").EnumerateArray().ToList();
    var pcRow = devices.First(d => d.GetProperty("name").GetString() == "simule pc");
    Check(devices.Count == 2 && pcRow.GetProperty("changes").GetInt64() == 4 && pcRow.GetProperty("last_change_at").ValueKind == JsonValueKind.String,
        "appareils relies, avec leur derniere modification envoyee");

    // What backup.sh writes after a run.
    var at = DateTime.UtcNow.AddHours(-2).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(Path.Combine(hub.DataDir, "backup-status.json"),
        $$"""{"state": "ok", "at": "{{at}}", "last_ok_at": "{{at}}", "message": "", "bytes": 26000000000, "files": 3165, "disk_total": 1000000000000, "disk_free": 600000000000, "seconds": 793}""");
    var ok = Json(await phone.Http.GetAsync("/server")).GetProperty("backup");
    Check(ok.GetProperty("state").GetString() == "ok" && ok.GetProperty("files").GetInt64() == 3165 && ok.GetProperty("disk_free").GetInt64() == 600000000000,
        "derniere sauvegarde lue depuis backup-status.json");

    var old = DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(Path.Combine(hub.DataDir, "backup-status.json"), $$"""{"state": "ok", "at": "{{old}}", "last_ok_at": "{{old}}"}""");
    Check(Json(await phone.Http.GetAsync("/server")).GetProperty("backup").GetProperty("state").GetString() == "late",
        "sauvegarde de plus d'un jour et demi -> 'late' (une nuit a ete manquee)");
    Check((await hub.Anonymous().GetAsync("/server")).StatusCode == HttpStatusCode.Unauthorized, "sans jeton -> 401");
});

await Scenario("16b. Alerte sauvegarde : GET /server/backup et la commande status", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    var phone = await hub.Device("phone");
    var statusFile = Path.Combine(hub.DataDir, "backup-status.json");
    var options = new HubOptions { DataDir = hub.DataDir, Url = hub.Address.ToString().TrimEnd('/'), Downloads = false };
    async Task<(int Code, string Text)> Status()
    {
        var w = new StringWriter();
        var code = await HubStatus.RunAsync(options, w);
        return (code, w.ToString());
    }

    var never = Json(await phone.Http.GetAsync("/server/backup"));
    Check(never.GetProperty("state").GetString() == "unknown" && never.GetProperty("alert").GetBoolean() && never.GetProperty("days").ValueKind == JsonValueKind.Null,
        "jamais de sauvegarde : alerte, sans nombre de jours");
    var (code0, text0) = await Status();
    Check(code0 == 1 && text0.Contains("aucune sauvegarde n'a jamais reussi"), "status : jamais de sauvegarde -> ATTENTION, code 1");

    // What backup.sh writes before its first good copy: an empty last_ok_at.
    await System.IO.File.WriteAllTextAsync(statusFile, $$"""{"state": "absent", "at": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}", "last_ok_at": "", "message": "disque de sauvegarde non branche"}""");
    var absent = Json(await phone.Http.GetAsync("/server/backup"));
    Check(absent.GetProperty("state").GetString() == "absent" && absent.GetProperty("last_ok_at").ValueKind == JsonValueKind.Null && absent.GetProperty("alert").GetBoolean(),
        "disque absent, aucune bonne copie (last_ok_at vide) : alerte, last_ok_at null");

    var recent = DateTime.UtcNow.AddHours(-30).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(statusFile, $$"""{"state": "absent", "at": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}", "last_ok_at": "{{recent}}", "message": "disque de sauvegarde non branche"}""");
    var fine = Json(await phone.Http.GetAsync("/server/backup"));
    Check(!fine.GetProperty("alert").GetBoolean() && fine.GetProperty("days").GetInt32() == 1 && fine.GetProperty("last_ok_at").GetString() == recent,
        "derniere bonne copie il y a 30 h (une nuit sans disque) : pas encore d'alerte, 1 jour");
    var (code1, text1) = await Status();
    Check(text1.Contains("en service, version") && text1.Contains("derniere bonne copie") && text1.Contains("simule phone")
          && text1.Contains("Boite mail   : non configuree") && text1.Contains("telechargements desactives") && text1.Contains("Donnees"),
        "status : service, sauvegarde, boite mail, yt-dlp, donnees, appareils");
    Check(code1 == 0 || text1.Contains("moins de 10 %"), $"status : tout va bien -> code 0 (code {code1})");

    var old = DateTime.UtcNow.AddDays(-3).AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(statusFile, $$"""{"state": "absent", "at": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}", "last_ok_at": "{{old}}"}""");
    var late = Json(await phone.Http.GetAsync("/server/backup"));
    Check(late.GetProperty("alert").GetBoolean() && late.GetProperty("days").GetInt32() == 3, "derniere bonne copie il y a 3 jours : alerte, 3 jours");
    Check(Json(await phone.Http.GetAsync("/server")).GetProperty("backup").GetProperty("alert").GetBoolean(), "/server porte la meme alerte");
    // The apps' side (AkashicRecords.Sync.BackupAlert, same rule on the phone).
    using (var client = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), phone.Token))
    {
        var b = await client.ServerBackupAsync();
        Check(b is { Alert: true, Days: 3 } && AkashicRecords.Sync.BackupAlert.Warning(b) == "La sauvegarde du serveur n'a pas eu lieu depuis 3 jours (disque débranché ?)",
            "appli : « La sauvegarde du serveur n'a pas eu lieu depuis 3 jours (disque débranché ?) »");
    }
    using (var older = new AkashicRecords.Sync.HubClient("http://hub.invalid/", "t", new NotFoundHandler()))
        Check(await older.ServerBackupAsync() is null, "appli face a un hub plus ancien (pas de /server/backup) : rien, sans erreur");
    {
        var now = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Local);
        AkashicRecords.Sync.HubBackupStatus At(DateTime local, string state = "ok") =>
            new(state, null, new DateTimeOffset(local).ToString("O"), null, null, null, null, null, null);
        Check(AkashicRecords.Sync.BackupAlert.LastLine(At(new DateTime(2026, 12, 2, 3, 12, 0)), now) == "Dernière sauvegarde : hier à 03:12"
              && AkashicRecords.Sync.BackupAlert.LastLine(At(new DateTime(2026, 12, 3, 3, 31, 0)), now) == "Dernière sauvegarde : aujourd'hui à 03:31"
              && AkashicRecords.Sync.BackupAlert.LastLine(At(new DateTime(2026, 11, 24, 3, 30, 0)), now) == "Dernière sauvegarde : le 24/11 à 03:30"
              && AkashicRecords.Sync.BackupAlert.LastLine(new("absent", null, null, null, null, null, null, null, null), now) == "Dernière sauvegarde : jamais",
            "ligne « Dernière sauvegarde : hier à 03:12 » (aujourd'hui, le 24/11, jamais)");
        Check(AkashicRecords.Sync.BackupAlert.Warning(At(new DateTime(2026, 12, 1, 11, 0, 0)), new DateTimeOffset(now)) is null
              && AkashicRecords.Sync.BackupAlert.Warning(At(new DateTime(2026, 12, 1, 3, 0, 0), "failed"), new DateTimeOffset(now))?.EndsWith("(la copie échoue : voir l'écran Serveur)") == true
              && AkashicRecords.Sync.BackupAlert.Warning(new("unknown", null, null, null, null, null, null, null, null), new DateTimeOffset(now)) == "La sauvegarde du serveur n'a encore jamais eu lieu (disque débranché ?)",
            "avertissement au-dela de 2 jours seulement ; echec et jamais ont leurs mots");
    }
    var (code2, text2) = await Status();
    Check(code2 == 1 && text2.Contains("pas de sauvegarde depuis 3 jours"), "status : sauvegarde de 3 jours -> ATTENTION, code 1");

    // Mailbox with a problem, as MailWorker leaves it.
    await System.IO.File.WriteAllTextAsync(Path.Combine(hub.DataDir, "mail.json"), "{}");
    await System.IO.File.WriteAllTextAsync(Path.Combine(hub.DataDir, "mail-state.json"), """{"LastCheck":"2026-12-03T10:00:00","LastProblem":"535: Authentication failed"}""");
    var (_, text3) = await Status();
    Check(text3.Contains("535: Authentication failed"), "status : le dernier probleme de la boite mail");

    Check((await hub.Anonymous().GetAsync("/server/backup")).StatusCode == HttpStatusCode.Unauthorized, "/server/backup sans jeton -> 401");
    options.Url = "http://127.0.0.1:1";
    var (code4, text4) = await Status();
    Check(code4 == 1 && text4.Contains("NE REPOND PAS"), "status : service muet -> NE REPOND PAS, code 1");
});

await Scenario("16c. Verification mensuelle du disque de sauvegarde (backup-check.sh -> backup-check.json)", async hub =>
{
    var phone = await hub.Device("phone");
    var options = new HubOptions { DataDir = hub.DataDir, Url = hub.Address.ToString().TrimEnd('/'), Downloads = false };
    var fresh = DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(Path.Combine(hub.DataDir, "backup-status.json"), $$"""{"state": "ok", "at": "{{fresh}}", "last_ok_at": "{{fresh}}"}""");
    using var client = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), phone.Token);

    var none = await client.ServerBackupAsync();
    Check(none is { CheckState: null } && AkashicRecords.Sync.BackupAlert.CheckWarning(none) is null && AkashicRecords.Sync.BackupAlert.CheckLine(none) is null,
        "jamais verifie (hub sans la verification) : ni ligne ni avertissement");

    var checkFile = Path.Combine(hub.DataDir, ServerStatus.CheckFile);
    var at = DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(checkFile,
        $$"""{"state": "ok", "at": "{{at}}", "message": "copie du 2026-12-08 : bases, 3184 fichiers et coffres relus et complets", "problems": [], "backup_head": 12061, "smart_reallocated": 144}""");
    var ok = await client.ServerBackupAsync();
    Check(ok is { CheckState: "ok" } && AkashicRecords.Sync.BackupAlert.CheckWarning(ok) is null
          && AkashicRecords.Sync.BackupAlert.CheckLine(ok)?.EndsWith("tout est complet et se relit") == true,
        "verification d'il y a 5 jours, tout bon : ligne, pas d'avertissement");

    await System.IO.File.WriteAllTextAsync(checkFile,
        $$"""{"state": "problems", "at": "{{at}}", "message": "1 fichier(s) du catalogue illisible(s) sur le disque (endroit abime)", "problems": ["1 fichier(s) du catalogue illisible(s) sur le disque (endroit abime)"]}""");
    var bad = await client.ServerBackupAsync();
    Check(AkashicRecords.Sync.BackupAlert.CheckWarning(bad!) == "La vérification du disque de sauvegarde a trouvé un problème : 1 fichier(s) du catalogue illisible(s) sur le disque (endroit abime)"
          && AkashicRecords.Sync.BackupAlert.Warning(bad!) is null,
        "probleme trouve : l'avertissement le dit, la copie de nuit reste bonne");
    var w = new StringWriter();
    var code = await HubStatus.RunAsync(options, w);
    Check(code == 1 && w.ToString().Contains("la verification du disque de sauvegarde a trouve un probleme"), "status : probleme trouve -> ATTENTION, code 1");

    var old = DateTime.UtcNow.AddDays(-45).ToString("yyyy-MM-ddTHH:mm:ssZ");
    await System.IO.File.WriteAllTextAsync(checkFile, $$"""{"state": "ok", "at": "{{old}}", "message": ""}""");
    Check(AkashicRecords.Sync.BackupAlert.CheckWarning((await client.ServerBackupAsync())!) == "Le disque de sauvegarde n'a pas été vérifié depuis 45 jours",
        "pas de verification depuis 45 jours : avertissement");
    await System.IO.File.WriteAllTextAsync(checkFile, "{ pas du json");
    Check(AkashicRecords.Sync.BackupAlert.CheckWarning((await client.ServerBackupAsync())!) == "La vérification du disque de sauvegarde a échoué (voir l'écran Serveur)",
        "backup-check.json illisible : compte comme une verification echouee");
});

await Scenario("16d. Sante du disque du serveur (disk-health, en root -> disk-health.json)", async hub =>
{
    var phone = await hub.Device("phone");
    var options = new HubOptions { DataDir = hub.DataDir, Url = hub.Address.ToString().TrimEnd('/'), Downloads = false };
    using var client = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), phone.Token);
    var none = await client.ServerBackupAsync();
    Check(none is { HealthState: null } && AkashicRecords.Sync.BackupAlert.HealthLine(none) is null && AkashicRecords.Sync.BackupAlert.HealthWarning(none) is null,
        "jamais relevee (serveur sans le minuteur) : ni ligne ni avertissement");

    // smartctl -j -H -i -A, a SATA SSD like the mini-PC's: worn 3 %, 41 °C, 0 sectors replaced.
    static JsonDocument Sata(int life, long reallocated, long pending = 0, int temp = 41, bool passed = true) => JsonDocument.Parse($$$"""
        {"model_name": "GMK 256GB", "smart_status": {"passed": {{{(passed ? "true" : "false")}}}}, "temperature": {"current": {{{temp}}}},
         "power_on_time": {"hours": 1522},
         "ata_smart_attributes": {"table": [
            {"id": 5, "value": 100, "raw": {"value": {{{reallocated}}}}},
            {"id": 197, "value": 100, "raw": {"value": {{{pending}}}}},
            {"id": 231, "value": {{{life}}}, "raw": {"value": 0}}]}}
        """);
    var good = DiskHealth.Evaluate(Sata(97, 0), null, "/dev/sda");
    Check(good.State == "ok" && good.Problems.Count == 0 && good.Summary() == "GMK 256GB : 3 % d'usure, 41 °C, 1 522 h de marche, 0 secteur remplacé",
        $"SSD en bonne sante : ok, « {good.Summary()} »");
    var grew = DiskHealth.Evaluate(Sata(97, 8), good);
    Check(grew.State == "problems" && grew.Message == "secteurs remplacés : 8 (contre 0 au relevé précédent)", "secteurs remplaces en hausse : probleme");
    var t0 = DateTime.UtcNow;
    var grewAt = DiskHealth.Evaluate(Sata(97, 8), good, now: t0);
    var nextDay = DiskHealth.Evaluate(Sata(97, 8), grewAt, now: t0.AddDays(1));
    Check(nextDay.State == "problems" && nextDay.Message == grewAt.Message, "le lendemain, meme nombre : le probleme reste (une semaine)");
    var week = DiskHealth.Evaluate(Sata(97, 8), nextDay, now: t0.AddDays(8));
    Check(week.State == "ok" && week.Growth is null, "8 jours apres : le nouveau nombre est le normal, plus de probleme");
    Check(DiskHealth.Evaluate(Sata(97, 9), week, now: t0.AddDays(9)).Message == "secteurs remplacés : 9 (contre 8 au relevé précédent)", "puis une nouvelle hausse se voit");
    Check(DiskHealth.Evaluate(Sata(5, 0), null).Problems.Single() == "le disque est presque usé (5 % de vie restante)", "usé a 95 % : probleme");
    Check(DiskHealth.Evaluate(Sata(97, 0, pending: 2), null).Problems.Single() == "2 secteur(s) illisible(s) en attente", "secteurs en attente : probleme");
    Check(DiskHealth.Evaluate(Sata(97, 0, passed: false), null).Problems.Single().StartsWith("le disque se déclare en panne"), "SMART en echec : probleme");
    Check(DiskHealth.Evaluate(Sata(97, 0, temp: 72), null).Problems.Single() == "le disque chauffe : 72 °C", "72 °C : probleme");
    var nvme = DiskHealth.Evaluate(JsonDocument.Parse("""
        {"model_name": "NVMe X", "smart_status": {"passed": true},
         "nvme_smart_health_information_log": {"critical_warning": 0, "temperature": 38, "percentage_used": 12, "power_on_hours": 900, "media_errors": 0}}
        """), null);
    Check(nvme.State == "ok" && nvme.LifeLeft == 88 && nvme.Temperature == 38 && nvme.PowerOnHours == 900, "NVMe : usure, temperature, heures lues");

    // What the apps get, through GET /server/backup.
    var file = Path.Combine(hub.DataDir, DiskHealth.FileName);
    var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    await System.IO.File.WriteAllTextAsync(file, JsonSerializer.Serialize(good with { At = DateTime.UtcNow.AddHours(-5).ToString("O") }, json));
    var ok = await client.ServerBackupAsync();
    Check(ok is { HealthState: "ok" } && AkashicRecords.Sync.BackupAlert.HealthWarning(ok) is null
          && AkashicRecords.Sync.BackupAlert.HealthLine(ok)?.StartsWith("Santé : GMK 256GB : 3 % d'usure") == true,
        $"appli : ligne « {AkashicRecords.Sync.BackupAlert.HealthLine(ok!)} », pas d'avertissement");
    await System.IO.File.WriteAllTextAsync(file, JsonSerializer.Serialize(grew with { At = DateTime.UtcNow.AddHours(-5).ToString("O") }, json));
    var bad = await client.ServerBackupAsync();
    Check(AkashicRecords.Sync.BackupAlert.HealthWarning(bad!) == "Le disque du serveur montre un problème : secteurs remplacés : 8 (contre 0 au relevé précédent)",
        "appli : « Le disque du serveur montre un problème : … »");
    var w = new StringWriter();
    Check(await HubStatus.RunAsync(options, w) == 1 && w.ToString().Contains("ATTENTION : secteurs remplacés"), "status : probleme -> ATTENTION, code 1");
    await System.IO.File.WriteAllTextAsync(file, JsonSerializer.Serialize(good with { At = DateTime.UtcNow.AddDays(-4).ToString("O") }, json));
    Check(AkashicRecords.Sync.BackupAlert.HealthWarning((await client.ServerBackupAsync())!) == "La santé du disque du serveur n'a pas été relevée depuis 4 jours",
        "pas de releve depuis 4 jours : avertissement");
    var unread = DiskHealth.Evaluate(JsonDocument.Parse("{}"), null) with { State = "unavailable", Message = "smartctl absent" };
    await System.IO.File.WriteAllTextAsync(file, JsonSerializer.Serialize(unread with { At = DateTime.UtcNow.ToString("O") }, json));
    Check(AkashicRecords.Sync.BackupAlert.HealthWarning((await client.ServerBackupAsync())!) == "La santé du disque du serveur n'a pas pu être lue (smartctl absent)",
        "releve impossible : il le dit");
});

await Scenario("18. Ecran Serveur : parcourir le disque dossier par dossier", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    var phone = await hub.Device("phone");
    var none = Json(await phone.Http.GetAsync("/server/disk"));
    Check(none.GetProperty("state").GetString() == "none", "pas encore d'inventaire -> 'none'");

    // A small disk: big folder with a sub-folder, a tiny folder (folded), loose files.
    var disk = Path.Combine(hub.DataDir, "disque");
    Directory.CreateDirectory(Path.Combine(disk, "films", "2024"));
    Directory.CreateDirectory(Path.Combine(disk, "petit"));
    void Make(string rel, int mb) { using var f = System.IO.File.Create(Path.Combine(disk, rel)); f.SetLength(mb * 1024L * 1024); }
    Make("films/a.mkv", 5); Make("films/2024/b.mkv", 3); Make("gros.iso", 2);
    System.IO.File.WriteAllText(Path.Combine(disk, "petit", "note.txt"), "x");
    DiskIndex.Run(disk, Path.Combine(hub.DataDir, DiskIndex.FileName));

    var top = Json(await phone.Http.GetAsync("/server/disk"));
    var folders = top.GetProperty("folders").EnumerateArray().ToList();
    Check(top.GetProperty("state").GetString() == "ready" && top.GetProperty("size").GetInt64() == 10L * 1024 * 1024 + 1,
        "racine : taille totale de tout ce qui est dessous");
    Check(folders.Count == 1 && folders[0].GetProperty("name").GetString() == "films" && folders[0].GetProperty("size").GetInt64() == 8L * 1024 * 1024
          && top.GetProperty("small_folders").GetInt64() == 1,
        "dossiers du plus gros au plus petit ; les tout petits regroupes");
    Check(top.GetProperty("largest").EnumerateArray().First().GetProperty("name").GetString() == "gros.iso", "plus gros fichiers du dossier");

    var films = Json(await phone.Http.GetAsync("/server/disk?path=/films"));
    Check(films.GetProperty("path").GetString() == "/films" && films.GetProperty("folders")[0].GetProperty("name").GetString() == "2024",
        "on entre dans un dossier, puis dans ses sous-dossiers");
    var lost = Json(await phone.Http.GetAsync("/server/disk?path=/films/disparu"));
    Check(lost.GetProperty("path").GetString() == "/films", "dossier disparu depuis : on reste au plus profond connu");

    var r = Json(await phone.Http.PostAsync("/server/disk/refresh", null));
    Check(r.GetProperty("refreshing").GetBoolean() && System.IO.File.Exists(Path.Combine(hub.DataDir, DiskIndex.RequestName)),
        "Actualiser : le hub depose la demande pour la tache systeme");
});

await Scenario("19. Parcourir le disque : les fichiers du catalogue montrent ce qu'ils sont", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    hub.EntityTypes.Add("MediaFile");
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var photo = new string('a', 64);
    var orphan = new string('b', 64);
    var push = new PushRequest(null, new List<Mutation>
    {
        new(Guid.NewGuid().ToString(), "MediaFile", "1", 0, JsonSerializer.SerializeToElement(new { Path = "media\\archive\\Plage.HEIC", Hash = photo, Size = 3 }), false),
    });
    await pc.Http.PostAsJsonAsync("/sync/push", push, SimDevice.Wire);

    var disk = Path.Combine(hub.DataDir, "disque2", "aa");
    Directory.CreateDirectory(disk);
    using (var big = System.IO.File.Create(Path.Combine(disk, photo))) big.SetLength(2 * 1024 * 1024); // a folder under 1 MB would be folded
    System.IO.File.WriteAllText(Path.Combine(disk, orphan), "x");
    System.IO.File.WriteAllText(Path.Combine(disk, "chanson.mp3"), "m");
    DiskIndex.Run(Path.Combine(hub.DataDir, "disque2"), Path.Combine(hub.DataDir, DiskIndex.FileName));

    var files = Json(await pc.Http.GetAsync("/server/disk?path=/aa")).GetProperty("largest").EnumerateArray()
        .ToDictionary(f => f.GetProperty("name").GetString()!, f => f);
    var p = files[photo];
    Check(p.GetProperty("label").GetString() == "media/archive/Plage.HEIC" && p.GetProperty("kind").GetString() == "image" && p.GetProperty("hash").GetString() == photo,
        "fichier du catalogue : son chemin dans Akashic, son type, de quoi demander l'apercu");
    Check(files[orphan].GetProperty("kind").GetString() == "unknown" && files[orphan].GetProperty("label").ValueKind == JsonValueKind.Null,
        "fichier du serveur absent du catalogue : marque 'unknown'");
    Check(files["chanson.mp3"].GetProperty("kind").GetString() == "music" && files["chanson.mp3"].GetProperty("hash").ValueKind == JsonValueKind.Null,
        "fichier ordinaire : type d'apres son extension");

    // The hub's own blobs folder reads like the catalogue, not by hash.
    DiskIndex.Run(hub.DataDir, Path.Combine(hub.DataDir, DiskIndex.FileName));
    var blobsView = Json(await pc.Http.GetAsync("/server/disk?path=/blobs"));
    Check(blobsView.GetProperty("catalogue").GetBoolean() && blobsView.GetProperty("folders").EnumerateArray().Any(f => f.GetProperty("name").GetString() == "media"),
        "dossier blobs : range comme dans Akashic (media, music...), pas par empreinte");
    var archive = Json(await pc.Http.GetAsync("/server/disk?path=/blobs/media/archive"));
    var first = archive.GetProperty("largest")[0];
    Check(archive.GetProperty("path").GetString() == "/blobs/media/archive" && first.GetProperty("name").GetString() == "Plage.HEIC" && first.GetProperty("hash").GetString() == photo,
        "on descend dans le catalogue ; les fichiers gardent leur apercu");
});

await Scenario("20. Menage : un fichier que plus rien n'utilise est efface apres 30 jours", async hub =>
{
    hub.EntityTypes.Add("MediaFile");
    hub.EntityTypes.Add("Photo");
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    async Task<string> Up(string content)
    {
        var r = await pc.Http.PostAsync("/media", new ByteArrayContent(Encoding.UTF8.GetBytes(content)));
        return (await r.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    }
    string a = await Up("photo a"), b = await Up("photo b"), bEdit = await Up("photo b retouchee"), c = await Up("photo c supprimee"),
        d = await Up("envoye puis jamais liste"), e = await Up("image a agrandir");
    JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
    Mutation M(string type, string id, object payload) => new(Guid.NewGuid().ToString(), type, id, 0, J(payload), false);
    await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
    {
        M("MediaFile", "fa", new { Path = "media\\archive\\a.jpg", Hash = a, Size = 7 }),
        M("MediaFile", "fb", new { Path = "media\\archive\\b.jpg", Hash = b, Size = 7 }),
        M("MediaFile", "fbe", new { Path = "media\\archive\\b.jpg.edit-1a2b3c4d.jpg", Hash = bEdit, Size = 17 }),
        M("MediaFile", "fc", new { Path = "media\\archive\\c.jpg", Hash = c, Size = 17 }),
        M("Photo", "pa", new { ImagePath = "media\\archive\\a.jpg" }),
        M("Photo", "pb", new { ImagePath = "media\\archive\\b.jpg.edit-1a2b3c4d.jpg" }), // edited: its original stays
    }), SimDevice.Wire);
    hub.Get<ComputeStore>().AddJob("nomos-webphoto-4x", e, "x.jpg", 16, "pc");

    var options = hub.Get<HubOptions>();
    var blobs = hub.Get<BlobStore>();
    BlobCleaner.Report Run(int days) => BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), blobs, DateTime.UtcNow.AddDays(days));

    var first = Run(0);
    Check(first.DeletedFiles == 0 && first.DeletedBlobs == 0 && first.PendingFiles == 2,
        "1er passage : rien n'est efface, 2 fichiers en attente (la photo sans fiche, l'envoi jamais liste)");

    // The disk browser says which files are waiting, and shows what is outside the catalogue.
    DiskIndex.Run(hub.DataDir, Path.Combine(hub.DataDir, DiskIndex.FileName));
    JsonElement Disk(string p) => JsonDocument.Parse(pc.Http.GetStringAsync("/server/disk?path=" + Uri.EscapeDataString(p)).Result).RootElement;
    var archiveFiles = Disk("/blobs/media/archive").GetProperty("largest").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!, f => f);
    Check(archiveFiles["c.jpg"].GetProperty("note").GetString()!.StartsWith("Non relié") && archiveFiles["a.jpg"].GetProperty("note").ValueKind == JsonValueKind.Null,
        "navigateur : la photo sans fiche est marquee « Supprime · efface pour de bon le ... »");
    var outsideView = Disk("/blobs/" + DiskIndex.OutsideName).GetProperty("largest").EnumerateArray().ToDictionary(f => f.GetProperty("hash").GetString()!, f => f);
    Check(outsideView[d].GetProperty("note").GetString()!.StartsWith("Non relié") && outsideView[e].GetProperty("note").GetString()!.StartsWith("Dans Agrandir")
          && outsideView[e].GetProperty("label").GetString() == "x.jpg",
        "hors catalogue : chaque fichier dit s'il sert encore (Agrandir des images) ou quand il part");

    // Photo a is deleted in the app.
    await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
        { new(Guid.NewGuid().ToString(), "Photo", "pa", hub.Store.Rev("Photo", "pa"), null, true) }), SimDevice.Wire);

    var month = Run(31);
    Check(month.DeletedFiles == 1 && hub.Store.Current("MediaFile", "fc") is null && hub.Store.Current("MediaFile", "fa") is not null,
        "30 jours plus tard : la photo sans fiche quitte le catalogue ; celle supprimee hier attend encore");
    Check(!blobs.Exists(d) && !blobs.Exists(c) && blobs.Exists(a), "le fichier jamais liste et celui de la photo sans fiche sont effaces du disque");
    Check(blobs.Exists(b) && blobs.Exists(bEdit) && blobs.Exists(e), "une photo retouchee garde son original ; une image a agrandir reste");

    var later = Run(62);
    Check(!blobs.Exists(a) && !blobs.Exists(c) && hub.Store.Current("MediaFile", "fa") is null,
        "encore 30 jours : la photo supprimee dans l'app est effacee pour de bon");
    Check(blobs.Exists(b) && blobs.Exists(bEdit) && blobs.Exists(e) && later.PendingFiles == 0, "rien d'autre en attente");

    var status = JsonDocument.Parse(await (await pc.Http.GetAsync("/server")).Content.ReadAsStringAsync()).RootElement;
    Check(status.GetProperty("cleanup").GetProperty("grace_days").GetInt32() == 30, "l'ecran Serveur voit le menage");

    // « Effacer maintenant »: what the daily pass found unused at least an hour ago goes at once; what it finds now
    // (a file perhaps still being uploaded) is only marked.
    var g = await Up("photo g supprimee puis effacee maintenant");
    await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
        { M("MediaFile", "fg", new { Path = "media/archive/g.jpg", Hash = g, Size = 41 }) }), SimDevice.Wire);
    var now0 = JsonDocument.Parse(await (await pc.Http.PostAsync("/server/cleanup/now", null)).Content.ReadAsStringAsync()).RootElement;
    Check(now0.GetProperty("deleted_blobs").GetInt32() == 0 && now0.GetProperty("pending_files").GetInt32() == 1 && blobs.Exists(g),
        "Effacer maintenant : un fichier vu inutilise a l'instant reste (seulement marque)");
    var hourLater = BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), blobs, DateTime.UtcNow.AddHours(2), TimeSpan.FromHours(1));
    Check(!blobs.Exists(g) && hub.Store.Current("MediaFile", "fg") is null && hourLater.DeletedBlobs == 1 && hourLater.GraceDays == 30
          && blobs.Exists(b) && blobs.Exists(bEdit) && blobs.Exists(e),
        "Effacer maintenant, une heure apres : il part pour de bon, rien d'autre ne bouge");

    // « Fichiers supprimés »: a deleted picture can be looked at and taken back into the Archives.
    var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1 };
    var hPic = (await (await pc.Http.PostAsync("/media", new ByteArrayContent(jpeg))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    var hTxt = await Up("pas une image, supprimee aussi");
    await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
    {
        M("MediaFile", "fh", new { Path = "media/archive/Vacances.jpg.edit-1a2b3c4d.jpg", Hash = hPic, Size = jpeg.Length }),
        M("MediaFile", "ft", new { Path = "media/archive/notes.jpg", Hash = hTxt, Size = 30 }),
    }), SimDevice.Wire);
    Run(0);
    var deleted = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/deleted")).RootElement.EnumerateArray()
        .ToDictionary(i => i.GetProperty("hash").GetString()!, i => i);
    Check(deleted.TryGetValue(hPic, out var pic) && pic.GetProperty("name").GetString() == "Vacances.jpg.edit-1a2b3c4d.jpg"
          && pic.GetProperty("kind").GetString() == "image" && pic.GetProperty("goes_at").GetString() is not null && deleted.ContainsKey(hTxt),
        "Fichiers supprimes : la liste dit ce qu'etait chaque fichier et quand il part");
    DiskIndex.Run(hub.DataDir, Path.Combine(hub.DataDir, DiskIndex.FileName));
    var rootView = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/disk?path=/blobs")).RootElement;
    var delFolder = rootView.GetProperty("folders").EnumerateArray().FirstOrDefault(f => f.GetProperty("name").GetString() == DiskIndex.DeletedName);
    var delView = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/disk?path=" + Uri.EscapeDataString("/" + DiskIndex.DeletedName))).RootElement;
    Check(delFolder.ValueKind == JsonValueKind.Object && delFolder.GetProperty("note").GetString() is not null
          && delView.GetProperty("largest").EnumerateArray().Any(f => f.GetProperty("hash").GetString() == hPic && f.GetProperty("deleted").GetBoolean()),
        "navigateur : un dossier « Fichiers supprimes » en haut du catalogue, ses fichiers marques recuperables");
    var rec = JsonDocument.Parse(await (await pc.Http.PostAsJsonAsync("/server/deleted/recover", new { hashes = new[] { hPic, hTxt } })).Content.ReadAsStringAsync()).RootElement;
    var albumId = hub.Store.FindLive("PhotoAlbum", "Name", DeletedFiles.AlbumName);
    var photoPath = hub.Store.FindLive("Photo", "AlbumId", albumId ?? "-") is { } pid ? hub.Store.Current("Photo", pid)!.Value.GetProperty("ImagePath").GetString() : null;
    Check(rec.GetProperty("recovered").GetInt32() == 1 && rec.GetProperty("skipped").GetArrayLength() == 1 && albumId is not null
          && photoPath is not null && photoPath.StartsWith("media\\archive\\") && photoPath.EndsWith(".jpg") && hub.Store.FileHash(photoPath) == hPic,
        "Recuperer : l'image redevient une photo des Archives (album Recuperees) ; le fichier qui n'est pas une image est refuse");
    // A file the clean-up has not seen yet (sent, never put anywhere) can be linked too.
    var jpeg2 = jpeg.Concat(new byte[] { 1, 2, 3 }).ToArray();
    var hNew = (await (await pc.Http.PostAsync("/media", new ByteArrayContent(jpeg2))).Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    var unseen = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/deleted")).RootElement.EnumerateArray().FirstOrDefault(i => i.GetProperty("hash").GetString() == hNew);
    var rec2 = JsonDocument.Parse(await (await pc.Http.PostAsJsonAsync("/server/deleted/recover", new { hashes = new[] { hNew } })).Content.ReadAsStringAsync()).RootElement;
    Check(unseen.ValueKind == JsonValueKind.Object && unseen.GetProperty("goes_at").ValueKind == JsonValueKind.Null && rec2.GetProperty("recovered").GetInt32() == 1,
        "un fichier que le menage n'a pas encore vu est liste (sans date) et se relie aux Archives");
    var after = BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), blobs, DateTime.UtcNow.AddDays(40));
    Check(blobs.Exists(hPic) && !blobs.Exists(hTxt), "le menage garde l'image recuperee, efface l'autre");
    var deletedAfter = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/deleted")).RootElement;
    Check(deletedAfter.EnumerateArray().All(i => i.GetProperty("hash").GetString() != hPic), "l'image recuperee n'est plus dans la liste");
});

await Scenario("21. Retrait immediat : une ligne, ce qui va avec, ses fichiers, sans attendre le menage", async hub =>
{
    foreach (var t in new[] { "MediaFile", "Photo", "PhotoAlbum", "Observation", "Reference", "JournalEntry", "JournalPhoto", "CalendarEventLink" })
        hub.EntityTypes.Add(t);
    await hub.RestartAsync();
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    async Task<string> Up(string content)
    {
        var r = await pc.Http.PostAsync("/media", new ByteArrayContent(Encoding.UTF8.GetBytes(content)));
        return (await r.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    }
    string a = await Up("retrait a"), aEdit = await Up("retrait a retouchee"), b = await Up("retrait b, aussi sous un autre nom"),
        j = await Up("retrait photo du journal"), loose = await Up("retrait envoye jamais liste"), keep = await Up("retrait autre photo");
    JsonElement J(object o) => JsonSerializer.SerializeToElement(o);
    Mutation M(string type, string id, object payload) => new(Guid.NewGuid().ToString(), type, id, 0, J(payload), false);
    await pc.Http.PostAsJsonAsync("/sync/push", new PushRequest(null, new List<Mutation>
    {
        M("MediaFile", "fa", new { Path = "media/archive/a.jpg", Hash = a, Size = 9 }),
        M("MediaFile", "fae", new { Path = "media/archive/a.jpg.edit-1a2b3c4d.jpg", Hash = aEdit, Size = 19 }),
        M("MediaFile", "fb", new { Path = "media/archive/b.jpg", Hash = b, Size = 30 }),
        M("MediaFile", "fc", new { Path = "media/archive/c.jpg", Hash = b, Size = 30 }),
        M("MediaFile", "fj", new { Path = "media/photos/j.jpg", Hash = j, Size = 24 }),
        M("MediaFile", "fk", new { Path = "media/archive/k.jpg", Hash = keep, Size = 21 }),
        M("Photo", "p1", new { ImagePath = "media\\archive\\a.jpg.edit-1a2b3c4d.jpg", Title = "a" }),
        M("Photo", "p2", new { ImagePath = "media\\archive\\b.jpg", Title = "b" }),
        M("Photo", "p3", new { ImagePath = "media\\archive\\c.jpg", Title = "c, meme contenu que b" }),
        M("Photo", "pk", new { ImagePath = "media\\archive\\k.jpg", Title = "k" }),
        M("Observation", "o1", new { OwnerKind = "Photo", OwnerId = "p1", Subject = "s", Content = "c" }),
        M("Observation", "ok", new { OwnerKind = "Photo", OwnerId = "pk", Subject = "s", Content = "c" }),
        M("Reference", "r1", new { ObservationId = "o1", ProjectId = "x" }),
        M("JournalEntry", "j1", new { Title = "jour", Text = "texte", EntryDate = "2026-11-20", Tags = "" }),
        M("JournalPhoto", "jp1", new { EntryId = "j1", ImagePath = "media\\photos\\j.jpg" }),
        M("Observation", "o2", new { OwnerKind = "JournalEntry", OwnerId = "j1", Subject = "s", Content = "c" }),
        M("CalendarEventLink", "l1", new { Kind = "JournalEntry", PrimaryId = "j1", OwnerType = "Event", OwnerId = "e" }),
    }), SimDevice.Wire);
    var options = hub.Get<HubOptions>();
    var blobs = hub.Get<BlobStore>();
    // A preview already made, and a clean-up mark already set (the blob sent but never listed).
    var thumb = Path.Combine(options.DataDir, "thumbs", a[..2], a + ".jpg");
    Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
    File.WriteAllText(thumb, "apercu");
    BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), blobs, DateTime.UtcNow);
    var before = (await phone.Http.GetFromJsonAsync<PullResponse>("/sync/pull?since=0&limit=1000", SimDevice.Wire))!.HeadSeq;

    var unauth = await hub.Anonymous().PostAsJsonAsync("/media/purge", new { items = new[] { new { entity = "Photo", sync_id = "p1" } } });
    Check(unauth.StatusCode == HttpStatusCode.Unauthorized && hub.Store.Current("Photo", "p1") is not null, "sans jeton : refuse, rien ne bouge");
    var bad = await pc.Http.PostAsJsonAsync("/media/purge", new { items = new object[] { new { entity = "Photo" } } });
    var badHash = await pc.Http.PostAsJsonAsync("/media/purge", new { items = new object[] { new { hash = "xyz" } } });
    var unknown = await pc.Http.PostAsJsonAsync("/media/purge", new { items = new object[] { new { entity = "Recette", sync_id = "x" } } });
    var unknownRows = unknown.IsSuccessStatusCode ? JsonDocument.Parse(await unknown.Content.ReadAsStringAsync()).RootElement.GetProperty("rows").GetInt32() : -1;
    Check(bad.StatusCode == HttpStatusCode.BadRequest && badHash.StatusCode == HttpStatusCode.BadRequest && unknownRows == 0,
        "requete mal formee (ligne sans id, empreinte invalide) : 400 ; type que le hub ne tient pas : ignore, sans erreur");

    var res = JsonDocument.Parse(await (await pc.Http.PostAsJsonAsync("/media/purge", new
    {
        items = new object[]
        {
            new { entity = "Photo", sync_id = "p1", hash = aEdit },
            new { entity = "Photo", sync_id = "p2", hash = b },
            new { entity = "JournalEntry", sync_id = "j1" },
            new { hash = loose },
        },
    })).Content.ReadAsStringAsync()).RootElement;
    Check(res.GetProperty("rows").GetInt32() == 8 && res.GetProperty("files").GetInt32() == 4 && res.GetProperty("blobs").GetInt32() == 4,
        $"compte rendu : 8 lignes, 4 listages, 4 contenus ({res})");
    Check(new[] { ("Photo", "p1"), ("Photo", "p2"), ("Observation", "o1"), ("Reference", "r1"), ("JournalEntry", "j1"), ("JournalPhoto", "jp1"),
            ("Observation", "o2"), ("CalendarEventLink", "l1") }.All(r => hub.Store.Current(r.Item1, r.Item2) is null),
        "la photo, l'entree et ce que l'app supprime avec (photos du journal, observations, references, liens d'agenda) sont supprimes");
    Check(new[] { "fa", "fae", "fb", "fj" }.All(id => hub.Store.Current("MediaFile", id) is null)
          && hub.Store.Current("MediaFile", "fc") is not null && hub.Store.Current("MediaFile", "fk") is not null,
        "les listages du fichier et de ses versions partent ; le meme contenu sous le nom d'une autre photo reste");
    Check(!blobs.Exists(a) && !blobs.Exists(aEdit) && !blobs.Exists(j) && !blobs.Exists(loose) && !File.Exists(thumb),
        "contenus effaces du disque tout de suite, apercu compris");
    Check(blobs.Exists(b) && blobs.Exists(keep) && hub.Store.Current("Photo", "p3") is not null && hub.Store.Current("Photo", "pk") is not null
          && hub.Store.Current("Observation", "ok") is not null,
        "un contenu encore utilise et les autres photos ne bougent pas");
    var pulled = (await phone.Http.GetFromJsonAsync<PullResponse>($"/sync/pull?since={before}&limit=1000", SimDevice.Wire))!;
    Check(pulled.Rows.Count == 12 && pulled.Rows.All(r => r.Deleted && r.DeviceId == HubStore.HubDevice),
        "les autres appareils recoivent 12 suppressions, faites par le hub");
    var waiting = JsonDocument.Parse(await pc.Http.GetStringAsync("/server/deleted")).RootElement;
    Check(waiting.EnumerateArray().All(i => i.GetProperty("hash").GetString() is not { } h || (h != a && h != aEdit && h != j && h != loose)),
        "plus rien en attente du menage pour ces contenus");
    var again = JsonDocument.Parse(await (await pc.Http.PostAsJsonAsync("/media/purge", new
        { items = new object[] { new { entity = "Photo", sync_id = "p1", hash = aEdit }, new { hash = loose } } })).Content.ReadAsStringAsync()).RootElement;
    Check(again.GetProperty("rows").GetInt32() == 0 && again.GetProperty("files").GetInt32() == 0 && again.GetProperty("blobs").GetInt32() == 0,
        "la meme demande une seconde fois : rien a faire, pas d'erreur");
    var later = BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), blobs, DateTime.UtcNow.AddDays(40));
    Check(blobs.Exists(b) && blobs.Exists(keep) && later.Brake is null, "le menage suivant garde ce qui reste");
});

// ------------------------------------------------------------------------------------------
// Keyed cache stores (ComputeCache.cs): a profile slot's rows and files, sealed by the devices.

static byte[] TestMaster(byte seed) => Enumerable.Range(0, 32).Select(i => (byte)(seed + i * 7)).ToArray();

static string NewSlotDb(string dir, string name)
{
    var path = Path.Combine(dir, name + ".db");
    using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = "CREATE TABLE Recipe(Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Notes TEXT NOT NULL DEFAULT '', CreatedAt TEXT NOT NULL);";
    cmd.ExecuteNonQuery();
    return path;
}

static void SlotSql(string db, string sql)
{
    using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}");
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}

static string? SlotScalar(string db, string sql)
{
    using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}");
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    return cmd.ExecuteScalar()?.ToString();
}

static bool AnyFileContains(string dir, params string[] needles)
{
    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
    {
        byte[] bytes;
        try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); bytes = new byte[s.Length]; s.ReadExactly(bytes); }
        catch (IOException) { continue; }
        foreach (var n in needles)
        {
            if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(n)) >= 0) return true;
            if (bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(n)) >= 0) return true;
        }
    }
    return false;
}

await Scenario("22. Stockage cle : deux appareils echangent lignes et fichiers, le hub ne lit rien", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var keys = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(3));
    var work = Path.Combine(Path.GetTempPath(), "akashic-slot-smoke-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(work);
    try
    {
        var dbPc = NewSlotDb(work, "pc");
        var dbPhone = NewSlotDb(work, "phone");
        var tables = new[] { new AkashicRecords.Sync.SyncTable("Recipe", "Recipe") { MatchColumns = ["CreatedAt"] } };
        using var cpc = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, keys, "pc");
        using var cphone = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), phone.Token, keys, "phone");
        async Task Run(string db, AkashicRecords.Sync.CacheClient c) => await new AkashicRecords.Sync.SyncEngine(db, c, tables).RunAsync();

        SlotSql(dbPc, "INSERT INTO Recipe(Title, Notes, CreatedAt) VALUES ('Marqueur-titre-91c4', 'note-a', '2026-11-29T10:00:00')");
        await Run(dbPc, cpc);
        await Run(dbPhone, cphone);
        Check(SlotScalar(dbPhone, "SELECT Title || '|' || Notes FROM Recipe") == "Marqueur-titre-91c4|note-a", "le telephone recoit la ligne creee sur le PC");

        // Both edit a different field of the same row: merged field by field, on the devices.
        SlotSql(dbPc, "UPDATE Recipe SET Title = 'Marqueur-titre-pc'");
        SlotSql(dbPhone, "UPDATE Recipe SET Notes = 'note-telephone'");
        await Run(dbPc, cpc);
        await Run(dbPhone, cphone);
        await Run(dbPc, cpc);
        Check(SlotScalar(dbPc, "SELECT Title || '|' || Notes FROM Recipe") == "Marqueur-titre-pc|note-telephone"
              && SlotScalar(dbPhone, "SELECT Title || '|' || Notes FROM Recipe") == "Marqueur-titre-pc|note-telephone",
            "deux modifications de champs differents : fusionnees champ par champ des deux cotes");

        SlotSql(dbPhone, "INSERT INTO Recipe(Title, CreatedAt) VALUES ('Deuxieme', '2026-11-29T11:00:00')");
        await Run(dbPhone, cphone);
        SlotSql(dbPc, "DELETE FROM Recipe WHERE Title = 'Marqueur-titre-pc'");
        await Run(dbPc, cpc);
        await Run(dbPhone, cphone);
        Check(SlotScalar(dbPhone, "SELECT group_concat(Title) FROM Recipe") == "Deuxieme" && SlotScalar(dbPc, "SELECT group_concat(Title) FROM Recipe") == "Deuxieme",
            "une suppression et un ajout passent d'un appareil a l'autre");

        // Files: sealed by the device (as SlotFile does), only the hub keeps them.
        var plain = Encoding.UTF8.GetBytes("Marqueur-contenu-5d2e " + new string('x', 5000));
        var content = Encoding.UTF8.GetBytes(keys.Seal(plain, "test"));
        var name = keys.Keyed("media/archive/marqueur-chemin.jpg");
        var put = await cpc.PutAsync(name, content, "media/archive/marqueur-chemin.jpg");
        var head = await cphone.HeadAsync(name);
        Check(head is { } h && h.Size == content.Length && h.Hash == AkashicRecords.Sync.CacheClient.Sha256(content) && put.Hash == h.Hash,
            "objet depose : le hub donne sa taille et son empreinte (verification avant d'effacer la copie locale)");
        var listed = await cphone.ListAsync();
        Check(listed.Count == 1 && listed[0].Label == "media/archive/marqueur-chemin.jpg", "l'autre appareil liste l'objet et relit son etiquette");
        var got = await cphone.GetAsync(name);
        Check(got is not null && got.SequenceEqual(content) && keys.Open(Encoding.UTF8.GetString(got), "test").SequenceEqual(plain),
            "l'autre appareil le lit et le dechiffre");
        using (var ranged = new HttpRequestMessage(HttpMethod.Get, $"/compute/cache/objects/{name}"))
        {
            ranged.Headers.Range = new RangeHeaderValue(10, 19);
            ranged.Headers.Add("X-Cache-Id", keys.StoreId);
            ranged.Headers.Add("X-Cache-Key", keys.Proof);
            var resp = await phone.Http.SendAsync(ranged);
            var part = await resp.Content.ReadAsByteArrayAsync();
            Check(resp.StatusCode == HttpStatusCode.PartialContent && part.SequenceEqual(content.Skip(10).Take(10)), "lecture d'une plage (206)");
        }

        var folder = hub.Get<ComputeCache>().Folder(keys.StoreId);
        Check(Directory.Exists(folder) && folder.Replace('\\', '/').Contains("/compute/models/.cache/"), "range dans compute/models/.cache/<id>, hors du depot des fichiers");
        var blobDir = Path.Combine(hub.DataDir, "blobs");
        Check(!Directory.EnumerateFiles(blobDir, "*", SearchOption.AllDirectories).Any(f => Path.GetFileName(f) == name), "rien dans blobs/");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Check(!AnyFileContains(hub.DataDir, "Marqueur", "marqueur", "Recipe", "note-telephone", "Deuxieme", "media/archive"),
            "aucun fichier du hub ne contient un titre, un type, un chemin ou un contenu en clair");
        var log = string.Join("\n", Directory.EnumerateFiles(Path.Combine(hub.DataDir, "logs")).Select(f => File.ReadAllText(f)));
        Check(!log.Contains(keys.StoreId) && !log.Contains(name) && log.Contains("\tPUT\t/compute/cache/objects\t200"),
            "journal : ni l'identifiant du stockage ni le nom des objets, seulement la route");

        // Without the proof: refused, nothing changes.
        var other = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(9)).Proof;
        using var wrong = WithToken(hub, phone.Token);
        wrong.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
        wrong.DefaultRequestHeaders.Add("X-Cache-Key", other);
        var codes = new[]
        {
            (await wrong.GetAsync($"/compute/cache/objects/{name}")).StatusCode,
            (await wrong.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/compute/cache/objects/{name}"))).StatusCode,
            (await wrong.PutAsync($"/compute/cache/objects/{name}", new ByteArrayContent(new byte[] { 1, 2, 3 }))).StatusCode,
            (await wrong.DeleteAsync($"/compute/cache/objects/{name}")).StatusCode,
            (await wrong.GetAsync("/compute/cache/objects")).StatusCode,
            (await wrong.GetAsync("/compute/cache/rows/pull?since=0")).StatusCode,
            (await wrong.PostAsJsonAsync("/compute/cache/rows/push", new { mutations = Array.Empty<object>() })).StatusCode,
        };
        Check(codes.All(c => c == HttpStatusCode.Forbidden), $"mauvaise preuve : tout est refuse (403) ({string.Join(",", codes.Select(c => (int)c))})");
        Check((await cphone.GetAsync(name))?.SequenceEqual(content) == true, "l'objet est intact apres les essais refuses");
        using var noToken = hub.Anonymous();
        noToken.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
        noToken.DefaultRequestHeaders.Add("X-Cache-Key", keys.Proof);
        Check((await noToken.GetAsync($"/compute/cache/objects/{name}")).StatusCode == HttpStatusCode.Unauthorized, "sans jeton d'appareil : 401");
        Check(hub.Store.Devices().Count == 2, "aucun appareil de plus dans la liste du hub");

        // The hub's own clean-up and lists never see it.
        var options = hub.Get<HubOptions>();
        BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), hub.Get<BlobStore>(), DateTime.UtcNow.AddDays(400));
        BlobCleaner.Run(options, hub.Store, hub.Get<ComputeStore>(), hub.Get<BlobStore>(), DateTime.UtcNow.AddDays(800));
        Check(File.Exists(hub.Get<ComputeCache>().ObjectPath(keys.StoreId, name)) && File.Exists(Path.Combine(folder, "i")),
            "le menage (meme bien plus tard) n'y touche pas");
        DiskIndex.Run(hub.DataDir, Path.Combine(hub.DataDir, DiskIndex.FileName));
        var views = new[]
        {
            await pc.Http.GetStringAsync("/server/disk?path=" + Uri.EscapeDataString("/" + DiskIndex.DeletedName)),
            await pc.Http.GetStringAsync("/server/disk?path=" + Uri.EscapeDataString("/blobs")),
            await pc.Http.GetStringAsync("/server/disk?path=" + Uri.EscapeDataString("/blobs/" + DiskIndex.OutsideName)),
            await pc.Http.GetStringAsync("/server/deleted"),
        };
        Check(views.All(v => !v.Contains(name) && !v.Contains(name[2..]) && !v.Contains(keys.StoreId)),
            "ni les fichiers non relies, ni le catalogue, ni les fichiers supprimes ne le listent");

        // Delete: only with the proof.
        await cphone.DeleteAsync(name);
        Check(await cpc.HeadAsync(name) is null && (await cpc.ListAsync()).Count == 0 && !File.Exists(hub.Get<ComputeCache>().ObjectPath(keys.StoreId, name)),
            "suppression avec la preuve : l'objet part du disque du hub");
        Check(hub.Store.HeadSeq() == 0, "le catalogue normal n'a rien recu");
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(work, true); } catch (IOException) { }
    }
});

await Scenario("23. Stockages cles separes : deux cles, deux stockages, rien ne se melange", async hub =>
{
    var pc = await hub.Device("pc");
    var a = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(3));
    var b = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(4));
    using var ca = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, a, "pc");
    using var cb = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, b, "pc");
    var name = a.Keyed("x");
    await ca.PutAsync(name, new byte[] { 1, 2, 3 }, "a");
    JsonElement Row(string title) => JsonDocument.Parse("{\"Title\":\"" + title + "\"}").RootElement;
    await ca.PushAsync([new AkashicRecords.Sync.HubMutation("m1", "Recipe", "s1", 0, Row("t"), false)]);
    Check(a.StoreId != b.StoreId && (await cb.ListAsync()).Count == 0 && await cb.GetAsync(name) is null, "l'autre stockage ne voit pas l'objet");
    Check((await cb.PullAsync(0, 100)).Rows.Count == 0, "ni les lignes");
    var own = await ca.PullAsync(0, 100);
    Check(own.Rows.Count == 1 && own.Rows[0].EntityType == "Recipe" && own.Rows[0].EntityId == "s1" && own.Rows[0].DeviceId == "pc"
          && own.Rows[0].Payload!.Value.GetProperty("Title").GetString() == "t", "le sien relit type, id et contenu dechiffres");
    var again = await ca.PushAsync([new AkashicRecords.Sync.HubMutation("m1", "Recipe", "s1", 0, Row("t"), false)]);
    Check(again.Results[0].Status == "duplicate", "renvoi de la meme mutation : doublon");
    var stale = await ca.PushAsync([new AkashicRecords.Sync.HubMutation("m2", "Recipe", "s1", 0, Row("u"), false)]);
    Check(stale.Results[0].Status == "conflict" && stale.Results[0].Current?.Payload?.GetProperty("Title").GetString() == "t",
        "base perimee : conflit, avec l'etat courant dechiffre");
});

await Scenario("24. Gros fichiers (videos) : envoi en flux, lecture par plages", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    const long size = 48L * 1024 * 1024 + 12345; // bigger than the old in-memory paths, not a whole multiple of anything
    var file = Path.Combine(hub.DataDir, "grande-video.mp4");
    using (var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
    {
        await using (var f = File.Create(file))
        {
            var rng = new Random(24);
            var block = new byte[1024 * 1024];
            for (long done = 0; done < size;)
            {
                rng.NextBytes(block);
                var n = (int)Math.Min(block.Length, size - done);
                await f.WriteAsync(block.AsMemory(0, n));
                done += n;
            }
        }
    }
    string hash;
    await using (var f = File.OpenRead(file)) hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(f)).ToLowerInvariant();
    byte[] Slice(long offset, int count)
    {
        using var f = File.OpenRead(file);
        f.Position = offset;
        var b = new byte[count];
        f.ReadExactly(b);
        return b;
    }

    // Normal mode: the catalogue's blob store (POST /media), streamed by the sync library.
    using var hubClient = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), pc.Token);
    var before = GC.GetTotalAllocatedBytes(precise: true);
    await hubClient.UploadFileAsync(file, hash);
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
    Check(await hubClient.HasFileAsync(hash), "envoi d'un fichier de 48 Mo vers /media : le hub le garde sous son empreinte");
    Check(allocated < size / 2, $"envoye en flux : {allocated / (1024 * 1024)} Mo alloues pour {size / (1024 * 1024)} Mo envoyes (hub compris)");
    using (var ranged = new HttpRequestMessage(HttpMethod.Get, $"/media/{hash}"))
    {
        ranged.Headers.Range = new RangeHeaderValue(30_000_000, 30_000_000 + 65_535);
        var resp = await phone.Http.SendAsync(ranged);
        var part = await resp.Content.ReadAsByteArrayAsync();
        Check(resp.StatusCode == HttpStatusCode.PartialContent && part.AsSpan().SequenceEqual(Slice(30_000_000, 65_536))
              && resp.Content.Headers.ContentRange?.Length == size, "lecture d'une plage au milieu (206, Content-Range avec la taille entiere)");
    }
    var target = Path.Combine(hub.DataDir, "recue.mp4");
    Check(await new AkashicRecords.Sync.HubClient(hub.Address.ToString(), phone.Token).DownloadFileAsync(hash, target)
          && new FileInfo(target).Length == size, "l'autre appareil le recoit entier, verifie par son empreinte");

    // Keyed store (profile slot): an object put as a stream, read back by ranges only.
    var keys = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(5));
    using var cpc = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, keys, "pc");
    using var cphone = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), phone.Token, keys, "phone");
    var name = keys.Keyed("media/archive/video.mp4");
    before = GC.GetTotalAllocatedBytes(precise: true);
    await using (var f = File.OpenRead(file)) await cpc.PutAsync(name, f, size, hash, "media/archive/video.mp4");
    allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
    var held = await cphone.HeadAsync(name);
    Check(held is { } h && h.Size == size && h.Hash == hash, "objet de 48 Mo depose en flux dans un stockage cle : taille et empreinte justes");
    Check(allocated < size / 2, $"depose en flux : {allocated / (1024 * 1024)} Mo alloues (hub compris)");
    var offsets = new long[] { 0, 1_048_575, 25_000_000, size - 1000 };
    var allSame = true;
    foreach (var offset in offsets)
    {
        var count = (int)Math.Min(70_000, size - offset);
        var got = await cphone.GetRangeAsync(name, offset, count);
        allSame &= got is not null && got.AsSpan().SequenceEqual(Slice(offset, count));
    }
    Check(allSame, "lectures par plages (debut, bord d'un bloc, milieu, fin) identiques au fichier");
    var tail = await cphone.GetRangeAsync(name, size - 10, 100);
    Check(tail is { Length: 10 }, "plage qui depasse la fin : seulement ce qui existe");
    Check(await cphone.GetRangeAsync(keys.Keyed("absent"), 0, 10) is null, "objet absent : rien");

    // A video's preview on the hub (its frame at 1 s), when ffmpeg is around to make a small one.
    var ffmpeg = Environment.GetEnvironmentVariable("AKASHIC_HUB_FFMPEG");
    if (string.IsNullOrEmpty(ffmpeg)) { Console.WriteLine("    (AKASHIC_HUB_FFMPEG absent : apercu d'une vraie video non verifie)"); return; }
    var mp4 = Path.Combine(hub.DataDir, "court.mp4");
    var draw = Process.Start(new ProcessStartInfo(ffmpeg, $"-v error -y -f lavfi -i testsrc=size=640x360:rate=25 -t 3 -pix_fmt yuv420p \"{mp4}\"") { UseShellExecute = false })!;
    await draw.WaitForExitAsync();
    var r = await phone.Http.PostAsync("/media", new ByteArrayContent(await File.ReadAllBytesAsync(mp4)));
    var videoHash = (await r.Content.ReadFromJsonAsync<MediaResponse>(SimDevice.Wire))!.Hash;
    var t = await phone.Http.GetAsync($"/media/{videoHash}/thumb");
    var thumb = await t.Content.ReadAsByteArrayAsync();
    Check(t.StatusCode == HttpStatusCode.OK && thumb.Length > 500 && thumb[0] == 0xFF && thumb[1] == 0xD8, $"apercu d'une video : une image JPEG ({thumb.Length / 1024} Ko)");
}, hub => hub.MaxBlobMegabytes = 64);

await Scenario("25. Stockage cle retire en entier : tout part, les memes cles recoivent 410 pour de bon", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var keys = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(6));
    var others = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(7));
    using var cpc = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, keys, "pc");
    using var cphone = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), phone.Token, keys, "phone");
    using var cother = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, others, "pc");
    JsonElement Row(string title) => JsonDocument.Parse("{\"Title\":\"" + title + "\"}").RootElement;
    var name = keys.Keyed("media/archive/a.jpg");
    var thumb = keys.Keyed("media/archive/a.jpg#thumb");
    await cpc.PutAsync(name, Encoding.UTF8.GetBytes(keys.Seal(new byte[3000], "x")), "media/archive/a.jpg");
    await cpc.PutAsync(thumb, new byte[] { 9, 9, 9 }, "media/archive/a.jpg#thumb");
    await cpc.PushAsync([new AkashicRecords.Sync.HubMutation("m1", "Photo", "p1", 0, Row("t"), false)]);
    var otherName = others.Keyed("b");
    await cother.PutAsync(otherName, new byte[] { 1, 2, 3 }, "b");
    var cache = hub.Get<ComputeCache>();
    var folder = cache.Folder(keys.StoreId);
    Check(Directory.Exists(folder) && File.Exists(Path.Combine(folder, "i")), "le stockage existe avec objets et lignes");

    // Without the proof, nothing goes.
    using var wrong = WithToken(hub, phone.Token);
    wrong.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
    wrong.DefaultRequestHeaders.Add("X-Cache-Key", others.Proof);
    Check((await wrong.DeleteAsync("/compute/cache")).StatusCode == HttpStatusCode.Forbidden && (await cphone.ListAsync()).Count == 2,
        "mauvaise preuve : 403, le stockage reste entier");
    using var noHeaders = WithToken(hub, phone.Token);
    Check((await noHeaders.DeleteAsync("/compute/cache")).StatusCode == HttpStatusCode.BadRequest, "sans identifiant ni preuve : 400");
    using var noToken = hub.Anonymous();
    noToken.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
    noToken.DefaultRequestHeaders.Add("X-Cache-Key", keys.Proof);
    Check((await noToken.DeleteAsync("/compute/cache")).StatusCode == HttpStatusCode.Unauthorized && Directory.Exists(folder),
        "sans jeton d'appareil : 401, rien ne part");

    // With it (from the other device): the folder, the objects, the rows go.
    await cphone.RemoveStoreAsync();
    Check(!Directory.Exists(folder), "avec la preuve : le dossier du stockage (objets, base, -wal, -shm) a disparu");
    Check(cache.Removed(keys.StoreId) && !cache.Exists(keys.StoreId), "seule une marque reste");
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    var mark = Directory.EnumerateFiles(Path.Combine(cache.Root, "g")).Single();
    Check(new FileInfo(mark).Length == 64 && !File.ReadAllText(mark).Contains(keys.Proof), "la marque ne garde que l'empreinte de la preuve");

    // Every call with these keys now gets 410, writes included: nothing fills the store again.
    async Task<HttpStatusCode?> Status(Func<Task> call)
    {
        try { await call(); return null; }
        catch (AkashicRecords.Sync.HubException ex) { return ex.Status; }
    }
    var codes = new[]
    {
        await Status(() => cpc.GetAsync(name)),
        await Status(() => cpc.HeadAsync(name)),
        await Status(() => cpc.ListAsync()),
        await Status(() => cpc.PullAsync(0, 100)),
        await Status(() => cpc.PushAsync([new AkashicRecords.Sync.HubMutation("m2", "Photo", "p2", 0, Row("u"), false)])),
        await Status(() => cpc.PutAsync(name, new byte[] { 1 }, "media/archive/a.jpg")),
        await Status(() => cpc.DeleteAsync(name)),
    };
    Check(codes.All(c => c == HttpStatusCode.Gone), $"apres : lire, lister, tirer, pousser, deposer, supprimer : 410 ({string.Join(",", codes.Select(c => c is null ? "ok" : ((int)c).ToString()))})");
    try { await cpc.PullAsync(0, 10); }
    catch (Exception ex) { Check(AkashicRecords.Sync.CacheClient.IsGone(ex), "l'appareil reconnait la reponse (IsGone)"); }
    Check(!Directory.Exists(folder), "les essais n'ont pas recree le dossier");
    Check((await wrong.GetAsync("/compute/cache/rows/pull?since=0")).StatusCode == HttpStatusCode.Forbidden,
        "une autre preuve sur cet identifiant : toujours 403");
    Check(await Status(() => cpc.RemoveStoreAsync()) is null, "retirer encore (reponse perdue, nouvel essai) : succes, rien a faire");

    // The other store is untouched.
    Check((await cother.GetAsync(otherName))?.SequenceEqual(new byte[] { 1, 2, 3 }) == true, "un autre stockage n'est pas touche");

    // A store that never reached the hub: removing it leaves the mark all the same.
    var fresh = AkashicRecords.Sync.CacheKeys.FromMaster(TestMaster(8));
    using var cfresh = new AkashicRecords.Sync.CacheClient(hub.Address.ToString(), pc.Token, fresh, "pc");
    await cfresh.RemoveStoreAsync();
    Check(await Status(() => cfresh.PushAsync([new AkashicRecords.Sync.HubMutation("m1", "Photo", "p1", 0, Row("t"), false)])) == HttpStatusCode.Gone
          && !Directory.Exists(cache.Folder(fresh.StoreId)), "stockage jamais cree : retire quand meme, une copie restee ailleurs ne le recree pas");

    var log = string.Join("\n", Directory.EnumerateFiles(Path.Combine(hub.DataDir, "logs")).Select(f => File.ReadAllText(f)));
    Check(!log.Contains(keys.StoreId) && !log.Contains(fresh.StoreId) && log.Contains("\tDELETE\t/compute/cache\t200"),
        "journal : la route seulement, sans l'identifiant");
    Check(hub.Store.HeadSeq() == 0, "le catalogue normal n'a rien recu");
});

await Scenario("26. Reglages des appareils : gardes par appareil, repris par une reinstallation du meme genre", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    var oldPhone = await hub.Device("phone-old");
    var pc = await hub.Device("pc");
    var put = await oldPhone.Http.PutAsJsonAsync("/devices/me/settings",
        new { kind = "phone", settings = new Dictionary<string, string> { ["DisabledModules"] = "Budget", ["AppTheme"] = "Dark", ["TmdbApiKey"] = "k-123" } });
    Check(put.StatusCode == HttpStatusCode.OK, "le telephone envoie ses reglages");
    await pc.Http.PutAsJsonAsync("/devices/me/settings", new { kind = "pc", settings = new { AppStyle = "Classique" } });
    var again = await oldPhone.Http.PutAsJsonAsync("/devices/me/settings", new { kind = "phone", settings = new Dictionary<string, string> { ["DisabledModules"] = "Budget,Art", ["AppTheme"] = "Dark", ["TmdbApiKey"] = "k-123" } });
    Check(again.StatusCode == HttpStatusCode.OK, "un nouvel envoi remplace le precedent");

    Check((await pc.Http.PutAsJsonAsync("/devices/me/settings", new { kind = "tablet", settings = new { } })).StatusCode == HttpStatusCode.BadRequest,
        "genre inconnu -> 400");
    Check((await pc.Http.PutAsJsonAsync("/devices/me/settings", new { kind = "pc", settings = "x" })).StatusCode == HttpStatusCode.BadRequest,
        "reglages qui ne sont pas un objet -> 400");
    Check((await pc.Http.PutAsJsonAsync("/devices/me/settings", new { kind = "pc", settings = new { Big = new string('x', HubStore.MaxSettingsBytes) } })).StatusCode == HttpStatusCode.BadRequest,
        "reglages trop gros -> 400");

    // The old phone is gone (revoked); a fresh install pairs as a new device and lists what it can take back.
    hub.Store.Revoke(oldPhone.Id);
    var newPhone = await hub.Device("phone-new");
    var list = Json(await newPhone.Http.GetAsync("/devices/settings?kind=phone")).GetProperty("settings").EnumerateArray().ToList();
    Check(list.Count == 1 && list[0].GetProperty("device_id").GetString() == oldPhone.Id && list[0].GetProperty("revoked").GetBoolean()
          && list[0].GetProperty("name").GetString() == "simule phone-old" && !list[0].TryGetProperty("settings", out _),
        "la liste des telephones : l'ancien, retire, avec son nom, sans le contenu");
    var all = Json(await newPhone.Http.GetAsync("/devices/settings")).GetProperty("settings").GetArrayLength();
    Check(all == 2, "sans genre : tous les appareils (2)");

    var got = Json(await newPhone.Http.GetAsync($"/devices/{oldPhone.Id}/settings"));
    var s = got.GetProperty("settings");
    Check(got.GetProperty("kind").GetString() == "phone" && s.GetProperty("DisabledModules").GetString() == "Budget,Art"
          && s.GetProperty("TmdbApiKey").GetString() == "k-123", "le nouveau telephone recoit les derniers reglages de l'ancien, cles comprises");
    Check((await newPhone.Http.GetAsync("/devices/nobody/settings")).StatusCode == HttpStatusCode.NotFound, "appareil sans reglages -> 404");
    Check((await hub.Anonymous().GetAsync("/devices/settings")).StatusCode == HttpStatusCode.Unauthorized
          && (await hub.Anonymous().GetAsync($"/devices/{oldPhone.Id}/settings")).StatusCode == HttpStatusCode.Unauthorized, "sans jeton -> 401");
    Check(hub.Store.HeadSeq() == 0, "rien dans le catalogue synchronise : chaque appareil garde ses reglages");
});

// An older app's edit lacks the columns it does not know: the hub keeps their stored values (a newly added column must
// never wipe the other device's value), except a date whose flag that edit changed (IsDone without DoneAt).
{
    Console.WriteLine("\n[Cles absentes d'une modification : gardees par le hub]");
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static EntityState Stored(string s) => new(3, J(s), false, "pc", "2026-12-09T10:00:00Z");
    var kept = J(HubStore.CarryOver(J("""{"Text":"Appeler","IsDone":1}"""), Stored("""{"Text":"Appel","IsDone":1,"DoneAt":"2026-12-01","Servings":4,"_editedAt":"x"}"""))!);
    Check(kept.GetProperty("DoneAt").GetString() == "2026-12-01" && kept.GetProperty("Servings").GetInt32() == 4 && !kept.TryGetProperty("_editedAt", out _),
        "les colonnes inconnues de l'expediteur sont gardees (pas les cles _)");
    var unticked = J(HubStore.CarryOver(J("""{"Text":"Appel","IsDone":0}"""), Stored("""{"Text":"Appel","IsDone":1,"DoneAt":"2026-12-01"}"""))!);
    Check(unticked.GetProperty("DoneAt").ValueKind == JsonValueKind.Null, "une etape decochee par un appareil ancien perd sa date « fait le »");
    var explicitNull = J(HubStore.CarryOver(J("""{"Text":"Appel","IsDone":1,"DoneAt":null}"""), Stored("""{"Text":"Appel","IsDone":1,"DoneAt":"2026-12-01"}"""))!);
    Check(explicitNull.GetProperty("DoneAt").ValueKind == JsonValueKind.Null, "un null envoye explicitement reste null");
}

// The build of each device's app (header X-Akashic-Build), kept per device for the server screens.
{
    Console.WriteLine("\n[Version de l'app par appareil]");
    var dir = Path.Combine(Path.GetTempPath(), "akashic-hub-build-" + Guid.NewGuid().ToString("N"));
    try
    {
        var store = new HubStore(Path.Combine(dir, "hub.db"));
        store.Pair(store.CreatePairCode(10), "tel", "Téléphone");
        store.Touch("tel", "2026-12-01T10:00Z");
        store.Touch("tel"); // a call without the header keeps what was known
        Check(store.DeviceActivities().Single(d => d.DeviceId == "tel").Build == "2026-12-01T10:00Z", "la version envoyee est gardee");
        string?[] all = ["2026-12-01T10:00Z", "2026-12-09T10:00Z", null];
        Check(ServerStatus.OlderBuild("2026-12-01T10:00Z", all) && !ServerStatus.OlderBuild("2026-12-09T09:00Z", all) && !ServerStatus.OlderBuild(null, all),
            "« version plus ancienne » : plus d'un jour derriere la plus recente");
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}

await Scenario("27. Reservations par mail : rappel, nouvel horaire, annulation, billets seuls", async hub =>
{
    var store = hub.Store;
    var blobs = hub.Get<BlobStore>();
    var state = new MailWorker.State();
    var received = new DateTime(2026, 12, 1, 9, 0, 0);
    string Train(string departure, string arrival, string status = "Confirmed", string number = "TEST-777") => $$$"""
        <html><head><script type="application/ld+json">
        {"@context":"http://schema.org","@type":"TrainReservation","reservationNumber":"{{{number}}}","reservationStatus":"http://schema.org/Reservation{{{status}}}",
         "reservationFor":{"@type":"TrainTrip","trainNumber":"8823","departureStation":{"name":"Nantes"},"departureTime":"{{{departure}}}",
                           "arrivalStation":{"name":"Rennes"},"arrivalTime":"{{{arrival}}}"}}
        </script></head><body>test</body></html>
        """;
    Task<List<string>> Apply(string html, List<(string, byte[])>? pdfs = null) =>
        MailWorker.ApplyAsync(store, blobs, state, Bookings.Read(html, [], "Votre train", received), pdfs ?? [], "Votre train", received, CancellationToken.None);
    List<string> Live(string type) => store.Snapshot(type, null, null, 500).Entities.Where(e => !e.Deleted).Select(e => e.EntityId).ToList();
    string Field(string type, string id, string f) => store.Current(type, id) is { } p && p.TryGetProperty(f, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText()) : "";

    var first = Train("2026-12-22T07:00:00+01:00", "2026-12-22T08:15:00+01:00");
    var pdf = ("e-billet", Encoding.UTF8.GetBytes("%PDF-1.4 billet de test"));
    Check((await Apply(first, [pdf])).SequenceEqual([MailWorker.Added]), "premier mail : l'evenement est ajoute avec son billet");
    var events = Live("CalendarEvent");
    var id = events.Single();
    Check(Field("CalendarEvent", id, "StartHour") == "7" && Field("CalendarEvent", id, "Notes").Contains("Arrivée à 08:15."), "heure de depart, arrivee dans les notes");
    Check(Live("Ticket").Count == 1, "un billet");

    Check((await Apply(first, [pdf])).SequenceEqual([MailWorker.Seen]) && Live("CalendarEvent").Count == 1 && Live("Ticket").Count == 1,
        "le meme mail (rappel) : rien de neuf, ni evenement ni billet en double");

    var later = Train("2026-12-23T09:30:00+01:00", "2026-12-23T10:45:00+01:00");
    Check((await Apply(later)).SequenceEqual([MailWorker.Moved]), "nouvel horaire : l'evenement est deplace");
    Check(Live("CalendarEvent").Count == 1 && Field("CalendarEvent", id, "Date").StartsWith("2026-12-23") && Field("CalendarEvent", id, "StartHour") == "9",
        "toujours un seul evenement, au nouveau jour et a la nouvelle heure");
    var ticket = Live("Ticket").Single();
    Check(Field("Ticket", ticket, "Date") == "2026-12-23" && Field("Ticket", ticket, "Hour") == "9", "le billet suit l'evenement");

    // A booking added before events were remembered (only its old key): found by its number and route.
    var legacy = new MailWorker.State();
    var moved = await MailWorker.ApplyAsync(store, blobs, legacy, Bookings.Read(Train("2026-12-24T07:00:00+01:00", "2026-12-24T08:00:00+01:00"), [], "", received), [], "", received, CancellationToken.None);
    Check(moved.SequenceEqual([MailWorker.Moved]) && Live("CalendarEvent").Count == 1, "evenement ajoute avant ce changement : retrouve par son numero, deplace");

    Check((await Apply(Train("2026-12-24T07:00:00+01:00", "2026-12-24T08:00:00+01:00", status: "Cancelled"))).SequenceEqual([MailWorker.Cancelled]),
        "annulation : l'evenement est annule");
    Check(Field("CalendarEvent", id, "DeletedAt").Length > 0 && Field("CalendarEvent", id, "Title").StartsWith("Train Nantes"),
        "il va a la corbeille Akashic (recuperable), le reste de la ligne garde");
    Check(Field("Ticket", ticket, "DeletedAt") == Field("CalendarEvent", id, "DeletedAt"), "son billet va a la corbeille avec lui, meme horodatage");
    Check((await Apply(Train("2026-12-24T07:00:00+01:00", "2026-12-24T08:00:00+01:00", status: "Cancelled"))).SequenceEqual([MailWorker.Seen]),
        "la meme annulation une deuxieme fois : rien");

    var only = await MailWorker.ApplyAsync(store, blobs, state, [], [("billet-concert", Encoding.UTF8.GetBytes("%PDF-1.4 autre billet"))], "Vos billets", received, CancellationToken.None);
    var alone = Live("Ticket").Where(t => Field("Ticket", t, "EventTitle") == "Vos billets").ToList();
    Check(only.SequenceEqual([MailWorker.TicketsOnly]) && alone.Count == 1 && Field("Ticket", alone[0], "Date") == "2026-12-01" && Field("Ticket", alone[0], "EventId") == "null",
        "un mail avec seulement des PDF : les billets gardes, au jour du mail");

    // A pass cut short (connection dropped on the second mail): the first mail's booking, with no number to be found
    // by, is remembered on disk all the same, and the next pass does not add it (or its ticket) again.
    var saved = "";
    var cut = new MailWorker.State();
    var noNumber = Train("2026-12-28T11:00:00+01:00", "2026-12-28T12:00:00+01:00", number: "");
    var noNumberPdf = ("billet-sans-numero", Encoding.UTF8.GetBytes("%PDF-1.4 billet sans numero"));
    Task<int> Mail(MailWorker.State s, uint uid) => uid == 1
        ? MailWorker.ApplyAsync(store, blobs, s, Bookings.Read(noNumber, [], "Votre train", received), [noNumberPdf], "Votre train", received, CancellationToken.None)
            .ContinueWith(t => t.Result.Count(o => o != MailWorker.Seen))
        : throw new IOException("connexion perdue");
    var eventsBefore = Live("CalendarEvent").Count;
    var ticketsBefore = Live("Ticket").Count;
    try { await MailWorker.ReadMailsAsync(cut, [1, 2], uid => Mail(cut, uid), s => saved = JsonSerializer.Serialize(s)); }
    catch (IOException) { }
    var reread = JsonSerializer.Deserialize<MailWorker.State>(saved)!;
    Check(reread.LastUid == 1 && Live("CalendarEvent").Count == eventsBefore + 1, "passe interrompue : l'etat du premier mail est ecrit");
    await MailWorker.ReadMailsAsync(reread, [1, 2], uid => uid == 1 ? Mail(reread, 1) : Task.FromResult(0), _ => { });
    var again = JsonSerializer.Deserialize<MailWorker.State>(saved)!;
    again.LastUid = 0; // even read once more from the start (a first look), the booking is known
    await MailWorker.ReadMailsAsync(again, [1], uid => Mail(again, uid), _ => { });
    Check(Live("CalendarEvent").Count == eventsBefore + 1 && Live("Ticket").Count == ticketsBefore + 1,
        "la passe suivante n'ajoute ni la reservation sans numero ni son billet une deuxieme fois");
});

// Bookings added by the hub before 9 December 2026: mail-state.json lists them under their old key (it held the time),
// Events and Pdfs are empty. A reminder or a forward of one must find its event, not add a second one.
await Scenario("28. Reservations par mail ajoutees avant le 9 decembre : pas de doublon", async hub =>
{
    var store = hub.Store;
    var blobs = hub.Get<BlobStore>();
    var received = new DateTime(2026, 12, 1, 9, 0, 0);
    List<string> Live(string type) => store.Snapshot(type, null, null, 500).Entities.Where(e => !e.Deleted).Select(e => e.EntityId).ToList();
    string Field(string type, string id, string f) => store.Current(type, id) is { } p && p.TryGetProperty(f, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText()) : "";
    List<string> Events() => Live("CalendarEvent").Where(e => Field("CalendarEvent", e, "DeletedAt").Length == 0).ToList();
    string Ics(string method, params string[] events) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + (method.Length > 0 ? $"METHOD:{method}\r\n" : "")
        + string.Concat(events.Select(e => "BEGIN:VEVENT\r\n" + e.Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n";
    List<Booking> Read(string ics) => Bookings.Read(null, [ics], "Invitation", received);
    // What the hub of before wrote: the event row (notes in the old wording), the booking's old key in Added.
    var legacy = new MailWorker.State();
    async Task<string> AddedBefore(Booking b, List<(string Name, byte[] Bytes)>? pdfs = null)
    {
        var tickets = new List<(string, string, long)>();
        foreach (var (name, bytes) in pdfs ?? [])
        {
            var saved = await blobs.SaveAsync(new MemoryStream(bytes), null, long.MaxValue, CancellationToken.None);
            tickets.Add((name, saved.Hash, saved.Size));
        }
        var rows = MailWorker.Rows(b with { Notes = (b.Reference.Length > 0 ? $"Réservation {b.Reference}. " : "") + "Ajouté depuis un mail reçu le 1 December 2026." }, tickets);
        store.Push(HubStore.HubDevice, rows);
        legacy.Added.Add(b.OldKey);
        return rows[0].EntityId;
    }
    Task<List<string>> Apply(List<Booking> bookings, List<(string, byte[])>? pdfs = null) =>
        MailWorker.ApplyAsync(store, blobs, legacy, bookings, pdfs ?? [], "Invitation", received, CancellationToken.None);

    // An invitation (.ics, a UID): the key no longer holds the time.
    var dentist = Ics("REQUEST", "UID:rdv-42@cabinet\nDTSTART:20261215T093000\nDTEND:20261215T100000\nSUMMARY:Dentiste");
    var dentistId = await AddedBefore(Read(dentist).Single());
    Check(Read(dentist).Single().Key != Read(dentist).Single().OldKey, "la cle d'une invitation a change (sans l'heure)");
    Check((await Apply(Read(dentist))).SequenceEqual([MailWorker.Seen]) && Events().Count == 1, "invitation ajoutee avant : le rappel ne cree pas de doublon");
    Check(legacy.Events.TryGetValue(Read(dentist).Single().Key, out var rec) && rec.EventId == dentistId, "l'evenement est retenu sous la nouvelle cle");
    var moved = Ics("REQUEST", "UID:rdv-42@cabinet\nDTSTART:20261216T110000\nDTEND:20261216T113000\nSUMMARY:Dentiste");
    Check((await Apply(Read(moved))).SequenceEqual([MailWorker.Moved]) && Events().Count == 1 && Field("CalendarEvent", dentistId, "Date").StartsWith("2026-12-16"),
        "puis un nouvel horaire le deplace");

    // A booking without a number (its title and day stand in for it).
    string Dinner(string status = "Confirmed") => $$$"""
        <script type="application/ld+json">{"@type":"FoodEstablishmentReservation","reservationStatus":"http://schema.org/Reservation{{{status}}}",
         "startTime":"2026-12-18T20:00:00+01:00","reservationFor":{"@type":"Restaurant","name":"Le Cèdre"}}</script>
        """;
    var dinnerId = await AddedBefore(Bookings.Read(Dinner(), [], "", received).Single());
    Check((await Apply(Bookings.Read(Dinner(), [], "", received))).SequenceEqual([MailWorker.Seen]) && Events().Count == 2,
        "reservation sans numero ajoutee avant : le rappel ne cree pas de doublon");
    Check((await Apply(Bookings.Read(Dinner("Cancelled"), [], "", received))).SequenceEqual([MailWorker.Cancelled])
          && Field("CalendarEvent", dinnerId, "DeletedAt").Length > 0, "et son annulation la met a la corbeille");

    // An old booking the user had removed: it does not come back.
    var concert = Ics("REQUEST", "UID:concert-7@billetterie\nDTSTART;VALUE=DATE:20261220\nSUMMARY:Concert");
    var concertId = await AddedBefore(Read(concert).Single());
    store.Push("pc", [new Mutation(Guid.NewGuid().ToString(), "CalendarEvent", concertId, store.Rev("CalendarEvent", concertId), null, true)]);
    Check((await Apply(Read(concert))).SequenceEqual([MailWorker.Seen]) && !Events().Any(e => Field("CalendarEvent", e, "Title") == "Concert"),
        "un evenement d'avant supprime par l'utilisateur ne revient pas");

    // A booking added before with its ticket (Pdfs empty): its reminder, same PDF, adds no second ticket; a new PDF is added.
    string Train(string number) => $$$"""
        <script type="application/ld+json">{"@type":"TrainReservation","reservationNumber":"{{{number}}}",
         "reservationFor":{"@type":"TrainTrip","trainNumber":"8823","departureStation":{"name":"Nantes"},"departureTime":"2026-12-22T07:00:00+01:00",
                           "arrivalStation":{"name":"Rennes"},"arrivalTime":"2026-12-22T08:15:00+01:00"}}</script>
        """;
    var ticketPdf = ("e-billet", Encoding.UTF8.GetBytes("%PDF-1.4 billet d'avant"));
    var trainId = await AddedBefore(Bookings.Read(Train("OLD-1"), [], "", received).Single(), [ticketPdf]);
    List<string> TicketsOf(string ev) => Live("Ticket").Where(t => Field("Ticket", t, "EventId") == ev).ToList();
    Check((await Apply(Bookings.Read(Train("OLD-1"), [], "", received), [ticketPdf])).SequenceEqual([MailWorker.Seen]) && TicketsOf(trainId).Count == 1,
        "rappel d'une reservation d'avant avec le meme billet : pas de billet en double");
    Check((await Apply(Bookings.Read(Train("OLD-1"), [], "", received), [("retour", Encoding.UTF8.GetBytes("%PDF-1.4 autre"))])).SequenceEqual([MailWorker.Added])
          && TicketsOf(trainId).Count == 2, "un autre PDF pour elle : ajoute");

    // #23: several events of one invitation under one UID stay several events.
    var series = Ics("REQUEST",
        "UID:cours@ecole\nDTSTART:20270105T180000\nSUMMARY:Cours de cuisine",
        "UID:cours@ecole\nDTSTART:20270112T180000\nSUMMARY:Cours de cuisine",
        "UID:cours@ecole\nDTSTART:20270119T180000\nSUMMARY:Cours de cuisine");
    Check(Read(series).Count == 3, "trois evenements sous un meme UID : trois reservations");
    Check((await Apply(Read(series))).SequenceEqual([MailWorker.Added, MailWorker.Added, MailWorker.Added])
          && Events().Count(e => Field("CalendarEvent", e, "Title") == "Cours de cuisine") == 3, "et trois evenements au calendrier");
    Check((await Apply(Read(series))).All(o => o == MailWorker.Seen), "le meme mail une deuxieme fois : rien de neuf");
    var main = Ics("REQUEST", "UID:yoga@salle\nDTSTART:20270106T190000\nRRULE:FREQ=WEEKLY\nSUMMARY:Yoga");
    var withChange = Ics("REQUEST", "UID:yoga@salle\nDTSTART:20270106T190000\nRRULE:FREQ=WEEKLY\nSUMMARY:Yoga",
        "UID:yoga@salle\nRECURRENCE-ID:20270113T190000\nDTSTART:20270114T190000\nSUMMARY:Yoga");
    Check(Read(withChange).Count == 2 && Read(withChange)[0].Key == Read(main).Single().Key,
        "une serie et une seance deplacee (RECURRENCE-ID) : deux reservations, la serie garde sa cle");
    var cancelOne = Ics("CANCEL", "UID:yoga@salle\nRECURRENCE-ID:20270113T190000\nDTSTART:20270114T190000\nSUMMARY:Yoga");
    Check(Read(cancelOne).Single().Key == Read(withChange)[1].Key, "l'annulation d'une seance vise cette seance seule");
});

// Schema v23: Collections' « Envies » (WishItem) and Art › Inspirations (Inspiration) are plain rows to the hub; the wish's
// cover counts as a file in use (FileColumns), so the clean-up never removes it while the row lives.
await Scenario("Envies et inspirations : deux nouveaux types, la couverture d'une envie est un fichier en usage", async hub =>
{
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone");
    var wish = Guid.NewGuid().ToString();
    var card = Guid.NewGuid().ToString();
    phone.SaveAs("WishItem", wish, new { List = "Lire", Title = "Tower Dungeon", Kind = "Manga", Priority = 3, CoverImagePath = @"media\covers\tower.jpg", Note = "", CreatedAt = "2026-12-09T10:00:00.0000000", UpdatedAt = "2026-12-09T10:00:00.0000000", DeletedAt = (string?)null });
    pc.SaveAs("Inspiration", card, new { Kind = "Citation", Title = "", Body = "Ce n'est pas le danger\nque j'aime.", Author = "Antoine de Saint-Exupéry", Tags = "courage", CreatedAt = "2026-12-09T11:00:00.0000000", UpdatedAt = "2026-12-09T11:00:00.0000000", DeletedAt = (string?)null });
    await phone.SyncAsync(); await pc.SyncAsync(); await phone.SyncAsync();
    Check(pc.State[wish].Type == "WishItem" && pc.State[wish].PayloadJson!.Contains("Tower Dungeon") && phone.State[card].Type == "Inspiration"
          && phone.State[card].PayloadJson!.Contains("que j'aime"), "une envie et une inspiration voyagent par le journal");
    Check(HubStore.FileColumns.Contains(("WishItem", "CoverImagePath")) && hub.Store.ReferencedPaths().Contains("media/covers/tower.jpg"),
        "la couverture d'une envie est comptee comme un fichier en usage");
    phone.Delete(wish);
    await phone.SyncAsync(); await pc.SyncAsync();
    Check(pc.State[wish].Deleted && !hub.Store.ReferencedPaths().Contains("media/covers/tower.jpg"), "l'envie rangee (ligne retiree) : sa couverture n'est plus comptee ici");
}, h => h.EntityTypes.AddRange(["WishItem", "Inspiration"]));

// A phone reinstalled leaves its old pairing behind: not seen for a month it is no longer « version plus ancienne », and
// another device can remove it (« Retirer », POST /devices/{id}/revoke) — never itself, never the hub.
await Scenario("Retirer un ancien appareil", async hub =>
{
    JsonElement Json(HttpResponseMessage r) => JsonDocument.Parse(r.Content.ReadAsStringAsync().Result).RootElement;
    var pc = await hub.Device("pc");
    var phone = await hub.Device("phone-new");
    var ghost = await hub.Device("phone-old");
    hub.Store.Touch("pc", "2026-12-09T10:00Z");
    hub.Store.Touch("phone-new", "2026-12-09T11:00Z");
    hub.Store.Touch("phone-old", "2026-11-01T10:00Z");
    using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(hub.DataDir, "hub.db")}"))
    {
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE devices SET last_seen_at = $at WHERE device_id = 'phone-old'";
        cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.AddDays(-40).ToString("O"));
        cmd.ExecuteNonQuery();
    }
    var rows = Json(await pc.Http.GetAsync("/server")).GetProperty("devices").EnumerateArray()
        .ToDictionary(d => d.GetProperty("id").GetString()!, d => (Stale: d.GetProperty("stale").GetBoolean(), Older: d.GetProperty("older").GetBoolean()));
    Check(rows["phone-old"] == (true, false) && rows["pc"] == (false, false) && rows["phone-new"] == (false, false),
        "pas vu depuis 40 jours : signale comme ancien, plus « version plus ancienne »");
    Check(ServerStatus.IsStale(DateTime.UtcNow.AddDays(-31).ToString("O"), DateTime.UtcNow) && !ServerStatus.IsStale(DateTime.UtcNow.AddDays(-29).ToString("O"), DateTime.UtcNow),
        "ancien : plus de 30 jours sans nouvelles");

    Check((await pc.Http.PostAsync("/devices/pc/revoke", null)).StatusCode == HttpStatusCode.BadRequest, "un appareil ne peut pas se retirer lui-meme");
    Check((await pc.Http.PostAsync($"/devices/{HubStore.HubDevice}/revoke", null)).StatusCode == HttpStatusCode.BadRequest, "le serveur ne se retire pas");
    Check((await pc.Http.PostAsync("/devices/personne/revoke", null)).StatusCode == HttpStatusCode.NotFound, "appareil inconnu -> 404");
    using (var anonymous = hub.Anonymous())
        Check((await anonymous.PostAsync("/devices/phone-old/revoke", null)).StatusCode == HttpStatusCode.Unauthorized, "sans jeton -> 401");
    Check((await pc.Http.PostAsync("/devices/phone-old/revoke", null)).StatusCode == HttpStatusCode.OK, "le PC retire l'ancien telephone");
    Check((await ghost.Http.GetAsync("/devices")).StatusCode == HttpStatusCode.Unauthorized, "son jeton ne marche plus");
    Check((await pc.Http.PostAsync("/devices/phone-old/revoke", null)).StatusCode == HttpStatusCode.NotFound, "deja retire -> 404");
    var names = Json(await phone.Http.GetAsync("/devices")).GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("device_id").GetString()).ToList();
    Check(!names.Contains("phone-old") && names.Contains("pc") && names.Contains("phone-new"), "il n'est plus dans la liste des appareils");
});

{
    Console.WriteLine("\n[Telechargements : la meme demande dans la meme zone n'est mise qu'une fois]");
    var dir = Path.Combine(Path.GetTempPath(), "akashic-dlstore-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var board = new DownloadStore(Path.Combine(dir, "downloads.db"));
        var zone = board.AddZone("Album", "Album");
        var a = board.AddJob("ytsearch1:Alone Alan Walker", "Alone", zone.Id, "phone");
        var b = board.AddJob("ytsearch1:Alone Alan Walker", "Alone — Alan Walker", zone.Id, "pc");
        Check(a.Id == b.Id && board.Jobs().Count(j => j.Query == a.Query) == 1, "partage du telephone + ⤓ du PC : un seul travail");
        var other = board.AddJob("ytsearch1:Alone Alan Walker", "Alone", null, "pc");
        Check(other.Id != a.Id, "une autre zone : un autre travail");
        board.Finish(a.Id, null, "introuvable");
        var again = board.AddJob("ytsearch1:Alone Alan Walker", "Alone", zone.Id, "pc");
        Check(again.Id == a.Id && board.Job(a.Id)?.Status == "queued", "un travail echoue est remis dans la file");
    }
    finally
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch { }
    }
}

var convertedModel = new byte[] { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 11, 0, 0 };
await Scenario("25. Modeles 3D : .blend converti a la demande, GLB direct et autres formats ignores", async hub =>
{
    var pc = await hub.Device("pc");
    using var client = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), pc.Token);

    var absent = await client.ThreeDModelsAsync();
    Check(!absent.Configured && absent.Models.Count == 0, "sans dossier source configure : aucune liste");
    using (var anonymous = hub.Anonymous())
        Check((await anonymous.GetAsync("/3d/models")).StatusCode == HttpStatusCode.Unauthorized, "liste 3D sans jeton : 401");

    var source = ThreeDModels.SourceDirectory(hub.Get<HubOptions>());
    var nested = Path.Combine(source, "personnel");
    Directory.CreateDirectory(nested);
    var glb = new byte[] { 0x67, 0x6C, 0x54, 0x46, 1, 2, 3 };
    var blend = new byte[] { 9, 8, 7 };
    await File.WriteAllBytesAsync(Path.Combine(nested, "maquette.glb"), glb);
    await File.WriteAllBytesAsync(Path.Combine(nested, "maquette.blend"), blend);
    await File.WriteAllBytesAsync(Path.Combine(nested, "autre.obj"), [6, 5, 4]);

    var listing = await client.ThreeDModelsAsync();
    Check(listing.Configured && listing.Models.Count == 2 &&
          listing.Models.Any(m => m.Path == "personnel/maquette.blend") &&
          listing.Models.Any(m => m.Path == "personnel/maquette.glb"),
        "les BLEND et GLB sont listes avec un chemin relatif, pas les autres formats");
    var blendModel = listing.Models.Single(m => m.Path == "personnel/maquette.blend");
    var glbModel = listing.Models.Single(m => m.Path == "personnel/maquette.glb");
    var converted = Path.Combine(hub.DataDir, "modele-converti.glb");
    Check(await client.Download3DModelAsync(blendModel, converted) &&
          (await File.ReadAllBytesAsync(converted)).SequenceEqual(convertedModel),
        "le BLEND choisi est converti en GLB puis telecharge en flux");
    Check((await File.ReadAllBytesAsync(Path.Combine(nested, "maquette.blend"))).SequenceEqual(blend),
        "la source BLEND reste intacte");
    var downloaded = Path.Combine(hub.DataDir, "modele-recu.glb");
    Check(await client.Download3DModelAsync(glbModel, downloaded) &&
          (await File.ReadAllBytesAsync(downloaded)).SequenceEqual(glb),
        "un GLB deja present est telecharge sans conversion");
    using var unknown = await pc.Http.GetAsync("/3d/models/" + new string('0', 64) + "/file");
    Check(unknown.StatusCode == HttpStatusCode.NotFound, "un modele absent n'est pas servi");
    using var invalid = await pc.Http.GetAsync("/3d/models/../file");
    Check(invalid.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, "un identifiant mal forme ne lit aucun autre fichier");
}, hub => hub.ThreeDConverter = new FakeThreeDModelConverter(convertedModel));

await Scenario("26. Modele BLEND : absence de Blender signalee au lieu d'une reponse trompeuse", async hub =>
{
    var pc = await hub.Device("pc");
    using var client = new AkashicRecords.Sync.HubClient(hub.Address.ToString(), pc.Token);
    var source = ThreeDModels.SourceDirectory(hub.Get<HubOptions>());
    Directory.CreateDirectory(source);
    await File.WriteAllBytesAsync(Path.Combine(source, "maquette.blend"), [1, 2, 3]);
    var model = (await client.ThreeDModelsAsync()).Models.Single();

    var explained = false;
    try
    {
        await client.Download3DModelAsync(model, Path.Combine(hub.DataDir, "preview.glb"));
    }
    catch (AkashicRecords.Sync.HubException e)
    {
        explained = e.Status == HttpStatusCode.ServiceUnavailable && e.Message.Contains("Blender", StringComparison.Ordinal);
    }
    Check(explained, "le client explique que Blender doit etre installe sur le serveur");
}, hub => hub.BlenderPath = "akashic-missing-blender-for-smoke-test");

Console.WriteLine($"\n{passed} verifications reussies, {failures} en echec.");
return failures == 0 ? 0 : 1;
