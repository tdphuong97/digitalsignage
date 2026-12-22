using SignageVienBa.Core;

namespace SignageVienBa.Tests;

/// <summary>
/// Temporary content against a real Worker (local only, see EndToEndTests). Uses TV 7, which no real TV has, so it never
/// meets the files the other end-to-end tests put on TV 1 and TV 2.
/// </summary>
[Trait("Category", "E2E")]
public class ScheduleEndToEndTests : IDisposable
{
    private static readonly string Url = Environment.GetEnvironmentVariable("SIGNAGE_E2E_URL") ?? "";
    private static readonly string Key = Environment.GetEnvironmentVariable("SIGNAGE_E2E_KEY") ?? "";
    private static readonly TvScreen Tv = new(7);
    private readonly string _dir = Directory.CreateTempSubdirectory("signage-e2e-sched-").FullName;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly List<string> _keys = [];

    public void Dispose()
    {
        var client = new SignageClient(_http, Url, Key);
        foreach (var k in _keys) { try { client.DeleteAsync(k, CancellationToken.None).GetAwaiter().GetResult(); } catch (SignageException) { } }
        _http.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<string> Put(Uploader uploader, string name, TempWindow? window = null)
    {
        var path = Path.Combine(_dir, name);
        await File.WriteAllBytesAsync(path, [0xFF, 0xD8, 0xFF, 1, 2, 3]);
        var key = await uploader.RunAsync(path, Uploader.TargetName(path), Tv, null, CancellationToken.None, window);
        _keys.Add(key);
        return key;
    }

    private static TempWindow Today(ScheduleInfo info, TempMode mode, bool purge = true)
    {
        var today = TempWindow.DayOf(info.ServerNow);
        return TempWindow.Days(today, today.AddDays(1), mode, purge);
    }

    private static TempWindow Later(ScheduleInfo info, TempMode mode, bool purge = true)
    {
        var today = TempWindow.DayOf(info.ServerNow);
        return TempWindow.Days(today.AddDays(3), today.AddDays(4), mode, purge);
    }

    [E2EFact]
    public async Task A_replace_picture_takes_over_for_its_days_and_the_old_ones_return_when_the_window_is_removed()
    {
        var client = new SignageClient(_http, Url, Key);
        var uploader = new Uploader(null, client);
        var info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        Assert.Equal(3, info.WorkerVersion);

        var a = await Put(uploader, "01-a.jpg");
        var b = await Put(uploader, "02-b.jpg");
        var noel = await Put(uploader, "99-noel.jpg", Today(info, TempMode.Replace));

        Assert.Equal([noel], await client.ListAsync(Tv, CancellationToken.None));
        info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        Assert.Equal([a, b, noel], info.Files);               // nothing is lost from the TV's own list
        Assert.Equal(TempPhase.Open, info.WindowOf(noel)!.StateAt(info.ServerNow));
        Assert.True(info.WindowOf(noel)!.Purge);

        await client.ClearWindowAsync(noel, CancellationToken.None);
        Assert.Equal([a, b, noel], await client.ListAsync(Tv, CancellationToken.None));
    }

    [E2EFact]
    public async Task What_the_app_works_out_is_what_the_TV_is_given()
    {
        var client = new SignageClient(_http, Url, Key);
        var uploader = new Uploader(null, client);
        var info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;

        var a = await Put(uploader, "01-a.jpg");
        var sale = await Put(uploader, "05-sale.jpg", Today(info, TempMode.Add, purge: false));
        var later = await Put(uploader, "07-later.jpg", Later(info, TempMode.Replace));
        var z = await Put(uploader, "09-z.jpg");

        var served = await client.ListAsync(Tv, CancellationToken.None);
        info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        Assert.Equal([a, sale, z], served);
        Assert.Equal(served, info.PlayingAt(info.ServerNow));   // the same rule in C# and in the Worker
        Assert.Equal(TempPhase.Waiting, info.WindowOf(later)!.StateAt(info.ServerNow));
        Assert.Equal([a, sale, later, z], info.Files);
    }

    [E2EFact]
    public async Task A_window_can_be_given_to_a_file_that_is_already_there_and_changed()
    {
        var client = new SignageClient(_http, Url, Key);
        var uploader = new Uploader(null, client);
        var info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        var a = await Put(uploader, "01-a.jpg");
        var promo = await Put(uploader, "50-promo.jpg");
        Assert.Equal([a, promo], await client.ListAsync(Tv, CancellationToken.None));

        await client.SetWindowAsync(promo, Later(info, TempMode.Add), CancellationToken.None);
        Assert.Equal([a], await client.ListAsync(Tv, CancellationToken.None));

        await client.SetWindowAsync(promo, Today(info, TempMode.Add), CancellationToken.None);
        Assert.Equal([a, promo], await client.ListAsync(Tv, CancellationToken.None));
        Assert.Equal(TempMode.Add, (await client.ScheduleAsync(Tv, CancellationToken.None))!.WindowOf(promo)!.Mode);
    }

    [E2EFact]
    public async Task Uploading_again_the_old_way_clears_the_window_and_deleting_forgets_it()
    {
        var client = new SignageClient(_http, Url, Key);
        var uploader = new Uploader(null, client);
        var info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        var a = await Put(uploader, "01-a.jpg");
        var x = await Put(uploader, "99-x.jpg", Later(info, TempMode.Replace));
        Assert.Equal([a], await client.ListAsync(Tv, CancellationToken.None));

        await Put(uploader, "99-x.jpg");   // what an app from before windows does
        Assert.Equal([a, x], await client.ListAsync(Tv, CancellationToken.None));
        Assert.Null((await client.ScheduleAsync(Tv, CancellationToken.None))!.WindowOf(x));

        await client.SetWindowAsync(x, Later(info, TempMode.Replace), CancellationToken.None);
        await client.DeleteAsync(x, CancellationToken.None);
        info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        Assert.Equal([a], info.Files);
        Assert.Empty(info.Windows);
    }

    [E2EFact]
    public async Task A_window_cannot_be_set_on_a_file_that_is_not_there()
    {
        var client = new SignageClient(_http, Url, Key);
        var info = (await client.ScheduleAsync(Tv, CancellationToken.None))!;
        var e = await Assert.ThrowsAsync<SignageException>(() =>
            client.SetWindowAsync("screen7/ghost.jpg", Today(info, TempMode.Add), CancellationToken.None));
        Assert.Contains("không còn trên TV", e.Message);
    }

    [E2EFact]
    public async Task Windows_need_the_API_key()
    {
        var info = (await new SignageClient(_http, Url, Key).ScheduleAsync(Tv, CancellationToken.None))!;
        var stranger = new SignageClient(_http, Url, "not-the-key");
        var e = await Assert.ThrowsAsync<SignageException>(() =>
            stranger.SetWindowAsync("screen7/a.jpg", Today(info, TempMode.Add), CancellationToken.None));
        Assert.Contains("Mã API không đúng", e.Message);
    }
}
