using JellyMoldCompanion.Picture;
using JellyMoldCompanion.Storage;

namespace JellyMoldCompanion.Tests;

/// <summary>Design §16 idea 11: black bars built into the picture, measured once per file.</summary>
public class PictureCropTests
{
    private static readonly Guid Film = Guid.Parse("f1f1f1f1f1f1f1f1f1f1f1f1f1f1f1f1");
    private static readonly FileStamp Remux = new("/films/Companion (2025).mkv", 41_000_000_000, Harness.Tuesday.AddDays(-30));
    private static readonly FileStamp Replaced = Remux with { Size = 38_500_000_000, Modified = Harness.Tuesday.AddDays(-1) };

    // What ffmpeg's cropdetect prints for a 2.39:1 film in a 1920 × 1080 frame, and for a black frame.
    private const string Scope =
        "[Parsed_cropdetect_0 @ 0x7c4f008b40] x1:0 x2:1919 y1:138 y2:941 w:1920 h:804 x:0 y:138 pts:1000 t:1.000000 limit:0.094000 crop=1920:804:0:138";
    private const string Black =
        "[Parsed_cropdetect_0 @ 0x7b61154480] x1:1919 x2:0 y1:1079 y2:0 w:-1918 h:-1078 x:1920 y:1080 pts:0 t:0.000000 limit:0.094000 crop=-1918:-1078:1920:1080";

    private static T Write<T>(Harness h, Func<HistoryStore, T> work)
    {
        T result = default!;
        h.Store.InTransaction(() => result = work(h.Store));
        return result;
    }

    private static PictureCrop Crop(string source, Bars bars, FileStamp? file = null, int width = 1920, int height = 1080, DateTimeOffset? at = null,
        string outcome = CropOutcomes.Measured) => new()
    {
        ItemId = Film,
        MediaSourceId = Film,
        Source = source,
        Outcome = outcome,
        Width = width,
        Height = height,
        Bars = bars,
        File = file ?? Remux,
        Samples = source == CropSources.Server ? 12 : 0,
        ReportedBy = source == CropSources.App ? Harness.Jon.Id : null,
        MeasuredAt = at ?? Harness.Tuesday,
    };

    // — Measuring —

    private static readonly TimeSpan Runtime = TimeSpan.FromMinutes(100);

    /// <summary>
    /// A pretend file: what the frame at each moment shows, by minute. Null is a black frame. Counts what was looked at.
    /// </summary>
    private sealed class Timeline(Func<double, Bars?> shape, Func<double, bool>? unreadable = null)
    {
        public List<double> Looked { get; } = [];

        public Task<IReadOnlyList<Bars>?> Look(TimeSpan at)
        {
            Looked.Add(at.TotalMinutes);
            if (unreadable?.Invoke(at.TotalMinutes) == true)
            {
                return Task.FromResult<IReadOnlyList<Bars>?>(null);
            }

            return Task.FromResult<IReadOnlyList<Bars>?>(shape(at.TotalMinutes) is { } bars ? [bars] : []);
        }

        public CropMeasurement Measure() => CropRules.Measure(Runtime, 1920, 1080, Look).GetAwaiter().GetResult();
    }

    private static readonly Bars ScopeBars = new(138, 138, 0, 0);
    private static readonly Bars ImaxBars = new(35, 35, 0, 0);

    [Fact]
    public void EightPointsThenEightInBetweenFromFivePercentToNinety()
    {
        var first = CropRules.SamplePoints(Runtime, 0);
        var second = CropRules.SamplePoints(Runtime, 1);
        Assert.Equal(8, first.Count);
        Assert.Equal(8, second.Count);
        Assert.Equal(TimeSpan.FromMinutes(5), first[0]);
        Assert.Equal(TimeSpan.FromMinutes(90), second[^1]);
        // Each of the second round's points sits between two of the first's.
        for (var i = 0; i < 7; i++)
        {
            Assert.True(first[i] < second[i] && second[i] < first[i + 1]);
        }

        Assert.Empty(CropRules.SamplePoints(TimeSpan.Zero, 0));
    }

    [Fact]
    public void EachSampleLooksAtOneKeyframeOfTheFirstRealVideoStream()
    {
        var args = CropRules.FfmpegArguments("/films/a b.mkv", TimeSpan.FromSeconds(147.7491));
        Assert.Equal(["-noaccurate_seek", "-ss", "147.749", "-skip_frame", "nokey", "-i", "/films/a b.mkv"], args.Skip(5).Take(7));
        Assert.Contains("0:V:0", args); // capital V: not cover art
        Assert.Contains("cropdetect=limit=0.094:round=2:reset=1:skip=0", args);
        Assert.Equal("1", args[args.ToList().IndexOf("-frames:v") + 1]);
    }

    [Fact]
    public void CropdetectsReportBecomesBars()
    {
        var frame = Assert.Single(CropRules.Frames(Scope, 1920, 1080));
        Assert.Equal(new Bars(138, 138, 0, 0), frame);
    }

    [Fact]
    public void ABlackFrameIsLeftOut() => Assert.Empty(CropRules.Frames(Black + "\n" + Black, 1920, 1080));

    [Fact]
    public void AScopeFilmIsMeasuredInOneRound()
    {
        var file = new Timeline(_ => ScopeBars);
        var measured = file.Measure();
        Assert.Equal(CropOutcomes.Measured, measured.Outcome);
        Assert.Equal(ScopeBars, measured.Bars);
        Assert.Equal(8, measured.Samples);
        Assert.Equal(8, file.Looked.Count);
    }

    [Fact]
    public void AStrayTallerFrameIsIgnored()
    {
        // Yellowjackets S03E08: 2.4:1 throughout, but one point lands on a frame with picture in the bars (a title card).
        // Thirty seconds either side it is gone, so it does not set the crop.
        var stray = CropRules.SamplePoints(Runtime, 0)[3].TotalMinutes;
        var file = new Timeline(m => Math.Abs(m - stray) < 0.05 ? new Bars(100, 100, 0, 0) : ScopeBars);
        var measured = file.Measure();
        Assert.Equal(ScopeBars, measured.Bars);
        Assert.Equal(10, file.Looked.Count); // eight, and a look either side of the stray one
    }

    [Fact]
    public void AnImaxSequenceThatLastsKeepsTheTallerPicture()
    {
        // The Dark Knight: mostly 2.39:1, with IMAX sequences under a quarter of the running time. The vote alone would
        // crop them; they are still there 30 seconds on, so the crop keeps the taller picture.
        var file = new Timeline(m => m is > 18 and < 34 ? ImaxBars : ScopeBars);
        var measured = file.Measure();
        Assert.Equal(CropOutcomes.Measured, measured.Outcome);
        Assert.Equal(ImaxBars, measured.Bars);
    }

    [Fact]
    public void ADarkSceneIsOutvoted()
    {
        // A night scene whose lower part is black reads as a deeper bottom bar; a fade reads as nothing at all.
        var points = CropRules.SamplePoints(Runtime, 0).Select(p => p.TotalMinutes).ToList();
        var file = new Timeline(m => Math.Abs(m - points[2]) < 0.05 ? new Bars(260, 260, 0, 0)
            : Math.Abs(m - points[5]) < 0.05 ? null
            : ScopeBars);
        var measured = file.Measure();
        Assert.Equal(ScopeBars, measured.Bars);
        Assert.Equal(7, measured.Samples);
        Assert.Equal(8, file.Looked.Count);
    }

    [Fact]
    public void DarkFramesWithLopsidedBarsDoNotCount()
    {
        // Planet Earth, "Ocean Deep": full frame, but half the points land on glowing animals in black water, which read
        // as 650 rows at the top and none at the bottom, or 740 columns at the left and 4 at the right. They count no
        // more than black frames, so the rest agree in one round.
        var file = new Timeline(m => (int)(m / 5) % 2 == 0 ? new Bars(650, 0, 172, 700) : Bars.None);
        var measured = file.Measure();
        Assert.Equal(CropOutcomes.Measured, measured.Outcome);
        Assert.Equal(Bars.None, measured.Bars);
        Assert.Contains("after one round", measured.Decision);
    }

    [Fact]
    public void ADarkLetterboxedFilmIsStillCropped()
    {
        // The same dark scenes in a 2.39:1 film: the lopsided frames drop out and the even ones settle the bars.
        var file = new Timeline(m => (int)(m / 5) % 2 == 0 ? new Bars(650, 138, 172, 700) : ScopeBars);
        Assert.Equal(ScopeBars, file.Measure().Bars);
    }

    [Fact]
    public void BarsALineOrTwoApartAgree()
    {
        var file = new Timeline(m => (int)m % 2 == 0 ? ScopeBars : new Bars(140, 136, 0, 0));
        var measured = file.Measure();
        Assert.Equal(new Bars(138, 136, 0, 0), measured.Bars);
        Assert.Equal(8, file.Looked.Count);
    }

    [Fact]
    public void ASecondRoundSettlesWhatTheFirstCouldNot()
    {
        // Three of the first eight land on dark scenes: five of eight is short of three quarters. All of the second
        // round's agree, so thirteen of sixteen do.
        var dark = CropRules.SamplePoints(Runtime, 0).Take(3).Select(p => p.TotalMinutes).ToList();
        var file = new Timeline(m => dark.Any(d => Math.Abs(m - d) < 0.05) ? new Bars(300, 300, 0, 0) : ScopeBars);
        var measured = file.Measure();
        Assert.Equal(ScopeBars, measured.Bars);
        Assert.Equal(16, file.Looked.Count);
        Assert.Contains("13 of 16", measured.Decision);
    }

    [Fact]
    public void AFileWhoseShapeKeepsChangingIsNotCropped()
    {
        // Three ratios for three eras: no shape has three quarters of the points after two rounds.
        var file = new Timeline(m => m < 35 ? new Bars(0, 0, 300, 300) : m < 65 ? new Bars(20, 20, 0, 0) : ScopeBars);
        var measured = file.Measure();
        Assert.Equal(CropOutcomes.Measured, measured.Outcome);
        Assert.Equal(Bars.None, measured.Bars);
        Assert.Equal(16, file.Looked.Count);
    }

    [Fact]
    public void BarsUnderTwoPercentAreIgnored()
    {
        // 4 columns at the left of a 16:9 episode is an encoder's ragged edge, not a bar; 21 rows is under 2% of 1080.
        Assert.Equal(Bars.None, new Timeline(_ => new Bars(21, 21, 4, 0)).Measure().Bars);
    }

    [Fact]
    public void AFourByThreeShowInAWideFrameHasBarsAtTheSides() =>
        Assert.Equal(new Bars(0, 0, 240, 240), new Timeline(_ => new Bars(0, 0, 240, 240)).Measure().Bars);

    [Fact]
    public void TooFewPointsWithAPictureIsNotTrusted()
    {
        var one = CropRules.SamplePoints(Runtime, 0)[0].TotalMinutes;
        var measured = new Timeline(m => Math.Abs(m - one) < 0.05 ? ScopeBars : null).Measure();
        Assert.Equal(CropOutcomes.Unmeasurable, measured.Outcome);
        Assert.Equal(Bars.None, measured.Bars);
    }

    [Fact]
    public void BarsLeavingUnderHalfTheFrameAreNotBelieved() =>
        Assert.Equal(CropOutcomes.Unmeasurable, new Timeline(_ => new Bars(300, 300, 0, 0)).Measure().Outcome);

    [Fact]
    public void FramesThatCouldNotBeReadAreCounted()
    {
        var measured = new Timeline(_ => ScopeBars, unreadable: _ => true).Measure();
        Assert.Equal(CropOutcomes.Unmeasurable, measured.Outcome);
        Assert.Equal(16, measured.Unread);
        Assert.Equal(16, measured.Looked);
    }

    // — What an app is given —

    [Fact]
    public void ThePluginsMeasurementWinsOverAnAppsReport()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(132, 132, 0, 0))));
        Write(h, s => { PictureCrops.Save(s, Crop(CropSources.Server, new Bars(138, 138, 0, 0))); return 0; });

        var rows = new PictureCropQueries(h.Database).ForSource(Film);
        Assert.Equal(2, rows.Count);
        var given = CropRules.Choose(rows, Remux)!;
        Assert.Equal(CropSources.Server, given.Source);
        Assert.Equal(138, given.Bars.Top);
    }

    [Fact]
    public void AnAppsReportIsGivenUntilThePluginHasMeasured()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0))));
        Write(h, s => { PictureCrops.Save(s, Crop(CropSources.Server, Bars.None, outcome: CropOutcomes.Failed)); return 0; });

        var given = CropRules.Choose(new PictureCropQueries(h.Database).ForSource(Film), Remux)!;
        Assert.Equal(CropSources.App, given.Source);
    }

    [Fact]
    public void SecondOpinionsOnlyEverCropLess()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0))));
        var kept = Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(130, 140, 0, 6), at: Harness.Tuesday.AddHours(1))));

        Assert.Equal(new Bars(130, 138, 0, 0), kept.Bars);
        Assert.Equal(new Bars(130, 138, 0, 0), Assert.Single(new PictureCropQueries(h.Database).ForSource(Film)).Bars);
    }

    [Fact]
    public void AReportInAnotherFrameSizeIsTheSameShareOfTheFrame()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0))));
        var kept = Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(270, 270, 0, 0), width: 3840, height: 2160)));

        Assert.Equal((1920, 1080), (kept.Width, kept.Height));
        Assert.Equal(new Bars(135, 135, 0, 0), kept.Bars);
    }

    [Fact]
    public void AReportOfAReplacedFileStartsAgain()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(0, 0, 0, 0))));
        var kept = Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0), file: Replaced)));
        Assert.Equal(new Bars(138, 138, 0, 0), kept.Bars);
    }

    [Fact]
    public void AReplacedFileIsNotGivenTheOldFilesBarsAndIsMeasuredAgain()
    {
        var measured = Crop(CropSources.Server, new Bars(138, 138, 0, 0));
        Assert.Null(CropRules.Choose([measured], Replaced));
        Assert.True(CropRules.NeedsMeasuring(measured, Replaced, Harness.Tuesday));
        Assert.False(CropRules.NeedsMeasuring(measured, Remux, Harness.Tuesday));
        Assert.True(CropRules.NeedsMeasuring(null, Remux, Harness.Tuesday));
    }

    [Fact]
    public void AFailedMeasurementIsTriedAgainAfterAWeek()
    {
        var failed = Crop(CropSources.Server, Bars.None, outcome: CropOutcomes.Failed);
        Assert.False(CropRules.NeedsMeasuring(failed, Remux, Harness.Tuesday.AddDays(6)));
        Assert.True(CropRules.NeedsMeasuring(failed, Remux, Harness.Tuesday.AddDays(7)));

        var nothingThere = Crop(CropSources.Server, Bars.None, outcome: CropOutcomes.Unmeasurable);
        Assert.False(CropRules.NeedsMeasuring(nothingThere, Remux, Harness.Tuesday.AddDays(30)));
    }

    [Fact]
    public void AMeasurementMadeAnOlderWayIsMadeAgain() =>
        Assert.True(CropRules.NeedsMeasuring(Crop(CropSources.Server, Bars.None) with { Method = CropRules.Method - 1 }, Remux, Harness.Tuesday));

    [Theory]
    [InlineData(0, 1080, 0, 0, 0, 0)]
    [InlineData(1920, 1080, -2, 0, 0, 0)]
    [InlineData(1920, 1080, 270, 270, 0, 0)]
    [InlineData(1920, 1080, 0, 0, 480, 480)]
    public void ImplausibleReportsAreRefused(int width, int height, int top, int bottom, int left, int right) =>
        Assert.NotNull(CropRules.CheckReport(width, height, new Bars(top, bottom, left, right)));

    [Fact]
    public void ForgettingAnItemClearsWhatWasMeasuredAndReported()
    {
        using var h = new Harness();
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0))));
        Write(h, s => { PictureCrops.Save(s, Crop(CropSources.Server, new Bars(138, 138, 0, 0))); return 0; });

        Assert.Equal(2, Write(h, s => PictureCrops.Forget(s, Film)));
        Assert.Empty(new PictureCropQueries(h.Database).ForSource(Film));
    }

    [Fact]
    public void TheCountsSayWhatHasBeenMeasured()
    {
        using var h = new Harness();
        Write(h, s => { PictureCrops.Save(s, Crop(CropSources.Server, new Bars(138, 138, 0, 0))); return 0; });
        Write(h, s => { PictureCrops.Save(s, Crop(CropSources.Server, Bars.None) with { MediaSourceId = Guid.NewGuid() }); return 0; });
        Write(h, s => PictureCrops.Report(s, Crop(CropSources.App, new Bars(138, 138, 0, 0))));

        Assert.Equal(new CropCounts(Measured: 2, WithBars: 1, Unmeasurable: 0, Failed: 0, Reported: 1), new PictureCropQueries(h.Database).Counts());
    }
}
