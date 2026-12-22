namespace SignageVienBa.Core;

public enum JobStage { Checking, Compressing, Uploading }

public readonly record struct JobProgress(JobStage Stage, double Fraction);

/// <summary>One file from the PC to one TV: check it, compress a video when needed, upload.</summary>
public sealed class Uploader(VideoTools? video, SignageClient client)
{
    public static string TempFolder { get; } = Path.Combine(Path.GetTempPath(), "SignageVienBa");

    /// <summary>The name the file will have on the TV (videos always end up as .mp4).</summary>
    public static string TargetName(string sourcePath) => MediaTypes.Of(sourcePath) switch
    {
        MediaKind.Video => NameRules.SafeName(sourcePath, ".mp4"),
        _ => NameRules.SafeName(sourcePath, Path.GetExtension(sourcePath)),
    };

    /// <summary>
    /// Uploads <paramref name="sourcePath"/> as <paramref name="targetName"/>; returns the key. With a
    /// <paramref name="window"/> the file plays only on those days. That is checked before anything is compressed or sent
    /// (a server from before v3 would ignore the window and play the file for ever), and again afterwards.
    /// </summary>
    public async Task<string> RunAsync(string sourcePath, string targetName, TvScreen tv,
        IProgress<JobProgress>? progress, CancellationToken ct, TempWindow? window = null)
    {
        if (!File.Exists(sourcePath)) throw new SignageException("Không tìm thấy file (đã bị xóa hoặc đổi tên?).");
        if (window is not null) await RequireWindowSupportAsync(tv, window, ct);

        var uploadPath = sourcePath;
        string? temp = null;
        try
        {
            switch (MediaTypes.Of(sourcePath))
            {
                case MediaKind.Image:
                    if (new FileInfo(sourcePath).Length > SignageClient.MaxUploadBytes)
                        throw new SignageException("Ảnh lớn hơn 95 MB, không tải lên được. Hãy xuất lại ảnh nhỏ hơn.");
                    break;

                case MediaKind.Video:
                    if (video is null)
                        throw new SignageException("Thiếu bộ nén video (ffmpeg). Hãy cài lại phần mềm.");
                    progress?.Report(new JobProgress(JobStage.Checking, 0));
                    var info = await video.ProbeAsync(sourcePath, ct);
                    if (!TvVideo.IsReady(info, sourcePath))
                    {
                        Directory.CreateDirectory(TempFolder);
                        temp = Path.Combine(TempFolder, Guid.NewGuid().ToString("N") + ".mp4");
                        var p = progress is null ? null : new Progress<double>(f => progress.Report(new JobProgress(JobStage.Compressing, f)));
                        await video.EncodeAsync(sourcePath, temp, info, p, ct);
                        if (new FileInfo(temp).Length > SignageClient.MaxUploadBytes)
                            throw new SignageException("Video sau khi nén vẫn lớn hơn 95 MB. Hãy cắt ngắn video.");
                        uploadPath = temp;
                    }
                    break;

                default:
                    var ext = Path.GetExtension(sourcePath);
                    throw new SignageException(string.IsNullOrEmpty(ext)
                        ? "Không hỗ trợ loại file này. Chỉ nhận ảnh JPG/PNG và video."
                        : $"Không hỗ trợ file {ext.ToLowerInvariant()}. Chỉ nhận ảnh JPG/PNG và video.");
            }

            var key = NameRules.KeyFor(tv, targetName);
            progress?.Report(new JobProgress(JobStage.Uploading, 0));
            var up = progress is null ? null : new Progress<double>(f => progress.Report(new JobProgress(JobStage.Uploading, f)));
            await client.UploadAsync(key, uploadPath, up, ct, window);
            if (window is not null) await VerifyWindowAsync(tv, key, window, ct);
            return key;
        }
        finally
        {
            if (temp is not null) VideoTools.TryDelete(temp);
        }
    }

    /// <summary>Refuses, before any work, a window the server cannot honour.</summary>
    private async Task RequireWindowSupportAsync(TvScreen tv, TempWindow window, CancellationToken ct)
    {
        var info = await client.ScheduleAsync(tv, ct);
        if (info is null)
            throw new SignageException("Máy chủ chưa biết hẹn giờ, nên chưa đưa file lên (đưa lên bây giờ thì ảnh sẽ chiếu mãi, không tự hết). " +
                "Nhờ IT cập nhật máy chủ lên bản 3 (có trong hướng dẫn cho IT), hoặc bỏ tick “Chiếu tạm thời”.");
        if (window.Problem(info.ServerNow) is { } problem) throw new SignageException(problem);
    }

    /// <summary>After the upload: did the server really record the window? If not the file is playing normally.</summary>
    private async Task VerifyWindowAsync(TvScreen tv, string key, TempWindow window, CancellationToken ct)
    {
        var info = await client.ScheduleAsync(tv, ct);
        var got = info?.WindowOf(key);
        if (got is not null && got.From == window.From && got.To == window.To && got.Mode == window.Mode && got.Purge == window.Purge)
            return;
        throw new SignageException("Đã đưa lên nhưng máy chủ chưa ghi nhận ngày chiếu, nên TV đang chiếu file này như bình thường. " +
            "Bấm Hẹn giờ ở dòng của file này trong danh sách để đặt lại, hoặc bấm Xóa.");
    }

    /// <summary>Removes compressed files left behind by a crash (older than half a day).</summary>
    public static void CleanTempFolder()
    {
        try
        {
            if (!Directory.Exists(TempFolder)) return;
            foreach (var f in Directory.EnumerateFiles(TempFolder, "*.mp4"))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(12))
                    VideoTools.TryDelete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
