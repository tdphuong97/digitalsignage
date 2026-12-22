using System.Net;
using System.Text;
using System.Text.Json;
using SignageVienBa.Core;

namespace SignageVienBa.Tests;

public class TempWindowTests
{
    private static readonly DateTimeOffset Noon24 = new(2026, 12, 24, 12, 0, 0, TimeSpan.FromHours(7));

    [Fact]
    public void Days_run_from_the_start_of_the_first_day_to_the_end_of_the_last_in_Vietnam_time()
    {
        var w = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), TempMode.Replace);
        // 00:00 on the 24th at +07:00 is 17:00 on the 23rd UTC; the window ends where the 27th starts
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 17, 0, 0, TimeSpan.Zero), w.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 17, 0, 0, TimeSpan.Zero), w.To);
        Assert.Equal(new DateOnly(2026, 12, 24), w.FirstDay);
        Assert.Equal(new DateOnly(2026, 12, 26), w.LastDay);
    }

    [Fact]
    public void The_days_do_not_depend_on_the_zone_of_the_PC()
    {
        // the same instants read back as the same days wherever they are shown
        var w = TempWindow.Days(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1), TempMode.Add);
        Assert.Equal(new DateOnly(2026, 1, 1), TempWindow.DayOf(w.From!.Value.ToOffset(TimeSpan.FromHours(-8))));
        Assert.Equal(new DateOnly(2026, 1, 1), w.FirstDay);
        Assert.Equal(new DateOnly(2026, 1, 1), w.LastDay);
    }

    [Theory]
    [InlineData("2026-12-24", "2026-12-26", "24/12 – 26/12/2026")]
    [InlineData("2026-12-24", "2026-12-24", "24/12/2026")]
    [InlineData("2026-12-30", "2027-01-02", "30/12/2026 – 02/01/2027")]
    public void Days_are_written_the_way_people_read_them(string first, string last, string expected) =>
        Assert.Equal(expected, TempWindow.Days(DateOnly.Parse(first), DateOnly.Parse(last), TempMode.Replace).DaysText);

    [Fact]
    public void A_window_is_open_from_its_first_instant_and_over_at_its_last()
    {
        var w = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 24), TempMode.Replace);
        Assert.Equal(TempPhase.Waiting, w.StateAt(w.From!.Value.AddMilliseconds(-1)));
        Assert.Equal(TempPhase.Open, w.StateAt(w.From.Value));
        Assert.Equal(TempPhase.Open, w.StateAt(w.To!.Value.AddMilliseconds(-1)));
        Assert.Equal(TempPhase.Ended, w.StateAt(w.To.Value));
    }

    [Fact]
    public void Problem_names_what_is_wrong_in_plain_words()
    {
        var ok = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), TempMode.Replace);
        Assert.Null(ok.Problem(Noon24.AddDays(-10)));
        Assert.Null(ok.Problem(Noon24));                               // today is inside it: fine
        Assert.Contains("đã qua", ok.Problem(Noon24.AddDays(5)));      // it is over
        var backwards = TempWindow.Days(new DateOnly(2026, 12, 26), new DateOnly(2026, 12, 24), TempMode.Replace);
        Assert.Contains("từ ngày bắt đầu", backwards.Problem(Noon24.AddDays(-10)));
        Assert.Contains("ngày kết thúc", new TempWindow(null, null, TempMode.Add).Problem(Noon24));
    }

    [Fact]
    public void Query_is_what_the_Worker_takes()
    {
        var w = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), TempMode.Replace);
        Assert.Equal("from=1798045200000&to=1798304400000&mode=replace&purge=1", w.Query());
        Assert.Equal("from=1798045200000&to=1798304400000&mode=add", (w with { Mode = TempMode.Add, Purge = false }).Query());
        Assert.Equal("to=1798304400000&mode=add", new TempWindow(null, w.To, TempMode.Add, false).Query());
    }

    [Fact]
    public void Status_text_says_what_the_TV_does_and_what_happens_to_the_file()
    {
        var w = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), TempMode.Replace);
        Assert.Equal("Chờ đến ngày, sẽ thay ảnh thường · 24/12 – 26/12/2026 · tự xóa sau đó", w.StatusText(Noon24.AddDays(-5)));
        Assert.Equal("Đang thay ảnh thường · 24/12 – 26/12/2026 · tự xóa sau đó", w.StatusText(Noon24));
        Assert.Equal("Đã hết hạn · 24/12 – 26/12/2026 · sắp tự xóa", w.StatusText(Noon24.AddDays(5)));
        var keep = w with { Mode = TempMode.Add, Purge = false };
        Assert.Equal("Đang chiếu thêm · 24/12 – 26/12/2026 · giữ lại", keep.StatusText(Noon24));
        Assert.Equal("Đã hết hạn · 24/12 – 26/12/2026 · giữ lại", keep.StatusText(Noon24.AddDays(5)));
    }

    // ---- what the TV plays: the same cases as worker\test\schedule.test.mjs ---------------------------------------

    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.FromHours(7));
    private static TempWindow Open(TempMode mode) => new(Now.AddHours(-1), Now.AddHours(1), mode);
    private static TempWindow Soon(TempMode mode) => new(Now.AddHours(1), Now.AddHours(2), mode);
    private static TempWindow Over(TempMode mode) => new(Now.AddHours(-3), Now.AddHours(-1), mode);

    private static ScheduleInfo Info(string[] files, params (string Key, TempWindow Window)[] windows) =>
        new(3, Now, files, windows.ToDictionary(w => w.Key, w => w.Window));

    [Fact]
    public void A_file_without_a_window_always_plays()
    {
        var info = Info(["01-a.jpg", "02-b.jpg"]);
        Assert.Equal(["01-a.jpg", "02-b.jpg"], info.PlayingAt(Now));
    }

    [Fact]
    public void An_open_replace_file_replaces_the_normal_files()
    {
        var info = Info(["01-a.jpg", "02-b.jpg", "99-noel.jpg"], ("99-noel.jpg", Open(TempMode.Replace)));
        Assert.Equal(["99-noel.jpg"], info.PlayingAt(Now));
    }

    [Fact]
    public void Before_and_after_its_days_a_replace_file_is_hidden_and_the_normal_files_play()
    {
        var files = new[] { "01-a.jpg", "99-noel.jpg" };
        Assert.Equal(["01-a.jpg"], Info(files, ("99-noel.jpg", Soon(TempMode.Replace))).PlayingAt(Now));
        Assert.Equal(["01-a.jpg"], Info(files, ("99-noel.jpg", Over(TempMode.Replace))).PlayingAt(Now));
    }

    [Fact]
    public void An_add_file_joins_the_rotation_in_name_order_only_while_open()
    {
        var files = new[] { "01-a.jpg", "05-sale.jpg", "09-z.jpg" };
        Assert.Equal(files, Info(files, ("05-sale.jpg", Open(TempMode.Add))).PlayingAt(Now));
        Assert.Equal(["01-a.jpg", "09-z.jpg"], Info(files, ("05-sale.jpg", Soon(TempMode.Add))).PlayingAt(Now));
    }

    [Fact]
    public void Replace_wins_over_add()
    {
        var files = new[] { "01-a.jpg", "05-sale.jpg", "90-x.jpg", "91-y.jpg" };
        var info = Info(files, ("05-sale.jpg", Open(TempMode.Add)), ("90-x.jpg", Open(TempMode.Replace)), ("91-y.jpg", Open(TempMode.Replace)));
        Assert.Equal(["90-x.jpg", "91-y.jpg"], info.PlayingAt(Now));
    }

    [Fact]
    public void With_only_waiting_files_the_TV_plays_nothing_and_the_app_can_tell_beforehand()
    {
        var info = Info(["99-noel.jpg"], ("99-noel.jpg", Soon(TempMode.Replace)));
        Assert.Empty(info.PlayingAt(Now));
        Assert.False(info.HasAlwaysPlayingFile());
        Assert.True(Info(["01-a.jpg", "99-noel.jpg"], ("99-noel.jpg", Soon(TempMode.Replace))).HasAlwaysPlayingFile());
        // the file about to be re-uploaded does not count as a file that is there to fall back on
        Assert.True(Info(["01-a.jpg", "99-noel.jpg"]).HasAlwaysPlayingFile(except: "01-A.jpg"));
        Assert.False(Info(["01-a.jpg"]).HasAlwaysPlayingFile(except: "01-A.jpg"));
    }

    [Fact]
    public void The_servers_answer_is_read_back_into_windows()
    {
        var json = """
            {"v":3,"now":1798000000000,"files":["01-a.jpg","99-noel.jpg","98-x.jpg"],
             "items":{"99-noel.jpg":{"from":1798045200000,"to":1798304400000,"mode":"replace","purge":true},
                      "98-x.jpg":{"from":null,"to":1798304400000,"mode":"add","purge":false}}}
            """;
        var info = ScheduleInfo.Parse(json);
        Assert.Equal(3, info.WorkerVersion);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798000000000), info.ServerNow);
        Assert.Equal(["01-a.jpg", "99-noel.jpg", "98-x.jpg"], info.Files);
        Assert.Null(info.WindowOf("01-a.jpg"));
        var noel = info.WindowOf("99-noel.jpg")!;
        Assert.Equal((TempMode.Replace, true), (noel.Mode, noel.Purge));
        Assert.Equal(new DateOnly(2026, 12, 24), noel.FirstDay);
        var x = info.WindowOf("98-x.jpg")!;
        Assert.Null(x.From);
        Assert.Equal((TempMode.Add, false), (x.Mode, x.Purge));
    }
}

public class ScheduleClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, bool HasKey)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Contains("X-Api-Key")));
            return Task.FromResult(respond(request));
        }
    }

    private static (SignageClient, FakeHandler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        return (new SignageClient(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }, "https://signage.example.dev/", "secret"), handler);
    }

    private static HttpResponseMessage Ok(string body = "OK") => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };

    private static readonly DateTimeOffset ServerNow = new(2026, 12, 22, 10, 0, 0, TimeSpan.FromHours(7));

    private static string ScheduleJson(string[] files, string items = "{}") =>
        $$"""{"v":3,"now":{{ServerNow.ToUnixTimeMilliseconds()}},"files":{{JsonSerializer.Serialize(files)}},"items":{{items}}}""";

    private static string ItemJson(string key, TempWindow w) =>
        JsonSerializer.Serialize(key) + ":{\"from\":" + w.From!.Value.ToUnixTimeMilliseconds() +
        ",\"to\":" + w.To!.Value.ToUnixTimeMilliseconds() +
        ",\"mode\":\"" + (w.Mode == TempMode.Replace ? "replace" : "add") +
        "\",\"purge\":" + (w.Purge ? "true" : "false") + "}";

    private static readonly TempWindow Noel = TempWindow.Days(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), TempMode.Replace);

    [Fact]
    public async Task Schedule_is_read_without_the_key_and_for_the_right_screen()
    {
        var (client, handler) = Make(_ => Ok(ScheduleJson(["screen2/a.jpg"])));
        var info = await client.ScheduleAsync(new TvScreen(2), CancellationToken.None);
        Assert.Equal(["screen2/a.jpg"], info!.Files);
        var seen = handler.Seen.Single();
        Assert.Equal("https://signage.example.dev/schedule.json?screen=2", seen.Url);
        Assert.False(seen.HasKey);
    }

    [Fact]
    public async Task A_server_without_schedule_answers_404_and_that_means_no_windows_yet()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await client.ScheduleAsync(new TvScreen(1), CancellationToken.None));
    }

    [Fact]
    public async Task A_broken_schedule_answer_is_a_plain_message()
    {
        var (client, _) = Make(_ => Ok("<html>oops</html>"));
        var e = await Assert.ThrowsAsync<SignageException>(() => client.ScheduleAsync(new TvScreen(1), CancellationToken.None));
        Assert.Contains("không đọc được", e.Message);
    }

    [Fact]
    public async Task Upload_with_a_window_puts_the_days_on_the_address()
    {
        var file = Path.Combine(Path.GetTempPath(), $"w-{Guid.NewGuid():N}.jpg");
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        try
        {
            var (client, handler) = Make(_ => Ok());
            await client.UploadAsync("screen2/99-noel.jpg", file, null, CancellationToken.None, Noel);
            Assert.Equal($"https://signage.example.dev/upload?name=screen2/99-noel.jpg&{Noel.Query()}", handler.Seen.Single().Url);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Set_and_clear_use_the_schedule_address_with_the_key()
    {
        var (client, handler) = Make(_ => Ok());
        await client.SetWindowAsync("screen2/99 noel.jpg", Noel, CancellationToken.None);
        await client.ClearWindowAsync("screen2/99 noel.jpg", CancellationToken.None);
        Assert.Equal((HttpMethod.Put, $"https://signage.example.dev/schedule?name=screen2/99%20noel.jpg&{Noel.Query()}", true), handler.Seen[0]);
        Assert.Equal((HttpMethod.Delete, "https://signage.example.dev/schedule?name=screen2/99%20noel.jpg", true), handler.Seen[1]);
    }

    [Fact]
    public async Task A_file_that_is_gone_is_explained_and_a_wrong_key_still_says_so()
    {
        var (gone, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var e = await Assert.ThrowsAsync<SignageException>(() => gone.SetWindowAsync("a.jpg", Noel, CancellationToken.None));
        Assert.Contains("không còn trên TV", e.Message);

        var (bad, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        e = await Assert.ThrowsAsync<SignageException>(() => bad.SetWindowAsync("a.jpg", Noel, CancellationToken.None));
        Assert.Contains("ngày kết thúc", e.Message);

        var (denied, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        e = await Assert.ThrowsAsync<SignageException>(() => denied.ClearWindowAsync("a.jpg", CancellationToken.None));
        Assert.Contains("Mã API không đúng", e.Message);
    }

    [Fact]
    public async Task A_plain_upload_is_not_given_a_window_message_when_the_address_is_wrong()
    {
        var file = Path.Combine(Path.GetTempPath(), $"w-{Guid.NewGuid():N}.jpg");
        await File.WriteAllBytesAsync(file, [1]);
        try
        {
            var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
            var e = await Assert.ThrowsAsync<SignageException>(() => client.UploadAsync("a.jpg", file, null, CancellationToken.None, Noel));
            Assert.Contains("Không tìm thấy máy chủ", e.Message);
        }
        finally { File.Delete(file); }
    }

    // ---- the Uploader's guards ------------------------------------------------------------------------------------

    private sealed class Picture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"noel-{Guid.NewGuid():N}.jpg");
        public Picture() => File.WriteAllBytes(Path, [0xFF, 0xD8, 0xFF, 1, 2, 3]);
        public void Dispose() => File.Delete(Path);
    }

    [Fact]
    public async Task A_server_from_before_windows_gets_nothing_so_the_picture_cannot_play_for_ever()
    {
        using var pic = new Picture();
        var (client, handler) = Make(r => r.RequestUri!.AbsolutePath == "/schedule.json"
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok());
        var e = await Assert.ThrowsAsync<SignageException>(() =>
            new Uploader(null, client).RunAsync(pic.Path, "noel.jpg", new TvScreen(1), null, CancellationToken.None, Noel));
        Assert.Contains("Máy chủ chưa biết hẹn giờ", e.Message);
        Assert.DoesNotContain(handler.Seen, s => s.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task A_window_that_is_already_over_by_the_servers_clock_is_refused_before_uploading()
    {
        using var pic = new Picture();
        var past = TempWindow.Days(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), TempMode.Replace);
        var (client, handler) = Make(r => r.RequestUri!.AbsolutePath == "/schedule.json" ? Ok(ScheduleJson([])) : Ok());
        var e = await Assert.ThrowsAsync<SignageException>(() =>
            new Uploader(null, client).RunAsync(pic.Path, "noel.jpg", new TvScreen(1), null, CancellationToken.None, past));
        Assert.Contains("đã qua", e.Message);
        Assert.DoesNotContain(handler.Seen, s => s.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task An_upload_the_server_did_not_record_is_reported_because_the_file_now_plays_normally()
    {
        using var pic = new Picture();
        // the server accepts the upload but its schedule never shows the window
        var (client, _) = Make(r => r.RequestUri!.AbsolutePath == "/schedule.json" ? Ok(ScheduleJson(["noel.jpg"])) : Ok());
        var e = await Assert.ThrowsAsync<SignageException>(() =>
            new Uploader(null, client).RunAsync(pic.Path, "noel.jpg", new TvScreen(1), null, CancellationToken.None, Noel));
        Assert.Contains("chưa ghi nhận ngày chiếu", e.Message);
        Assert.Contains("Hẹn giờ", e.Message);
    }

    [Fact]
    public async Task An_upload_the_server_recorded_succeeds_and_returns_the_key()
    {
        using var pic = new Picture();
        var posted = false;
        var (client, handler) = Make(r =>
        {
            if (r.Method == HttpMethod.Post) { posted = true; return Ok(); }
            return Ok(posted ? ScheduleJson(["noel.jpg"], "{" + ItemJson("noel.jpg", Noel) + "}") : ScheduleJson([]));
        });
        var key = await new Uploader(null, client).RunAsync(pic.Path, "noel.jpg", new TvScreen(1), null, CancellationToken.None, Noel);
        Assert.Equal("noel.jpg", key);
        // asked first, uploaded, asked again
        Assert.Equal(["GET", "POST", "GET"], handler.Seen.Select(s => s.Method.Method));
    }

    [Fact]
    public async Task Without_a_window_the_uploader_never_asks_about_schedules()
    {
        using var pic = new Picture();
        var (client, handler) = Make(_ => Ok());
        await new Uploader(null, client).RunAsync(pic.Path, "a.jpg", new TvScreen(1), null, CancellationToken.None);
        Assert.Equal(["POST"], handler.Seen.Select(s => s.Method.Method));
        Assert.DoesNotContain("from=", handler.Seen.Single().Url);
    }

    // ---- the diagnosis -------------------------------------------------------------------------------------------

    [Fact]
    public void A_TV_whose_files_are_all_waiting_is_a_warning_with_the_right_advice()
    {
        var tv = new TvScreen(1);
        var o = Diagnosis.TvContent(tv, [], ["99-noel.jpg"]);
        Assert.Equal(CheckStatus.Warning, o.Status);
        Assert.Contains("chờ đến ngày", o.Detail);
        Assert.Contains("không tick “Chiếu tạm thời”", o.Fix);
    }

    [Fact]
    public void A_TV_with_files_waiting_besides_those_playing_is_fine_and_says_so()
    {
        var o = Diagnosis.TvContent(new TvScreen(1), ["01-a.jpg"], ["01-a.jpg", "99-noel.jpg"]);
        Assert.Equal(CheckStatus.Ok, o.Status);
        Assert.Contains("1 nội dung đang chiếu (và 1 file chờ ngày hoặc đã hết hạn)", o.Detail);
    }

    [Fact]
    public void A_file_that_cannot_be_shown_is_found_even_while_it_waits()
    {
        var o = Diagnosis.TvContent(new TvScreen(1), ["01-a.jpg"], ["01-a.jpg", "99-noel.docx"]);
        Assert.Equal(CheckStatus.Warning, o.Status);
        Assert.Contains("99-noel.docx", o.Detail);
    }
}
