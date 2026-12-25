using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaBar.App;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.UiTests;

public sealed class LiveSessionTests
{
    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Time;
    }

    internal sealed class FixtureProvider : IQuotaProvider
    {
        public Origin Origin => Origin.Provider;
        public string Client => "codex";
        public int Calls;
        public Guid Fault;
        public ReadError Problem;
        public Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Calls);
            var b = request.Binding;
            if (b.Id == Fault) return Task.FromResult<ReadResult>(new ReadResult.Failure(Problem));
            return Task.FromResult<ReadResult>(new ReadResult.Success(b.Id, b.Generation, b.Pool, request.RequestedAt,
                [new(Demo.Short, new(Used: 34), request.RequestedAt.AddHours(2)),
                 new(Demo.Weekly, new(Used: 2), request.RequestedAt.AddDays(4))]));
        }
    }

    [Fact]
    public Task LocalModeCacheFailuresAndManualEntrySurviveReopen() => PrototypeTests.RunSta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("QuotaBar-test-");
        var path = Path.Combine(folder.FullName, "local.sqlite3");
        var settings = new LocalProfiles(Enumerable.Range(1, 3).Select(i =>
            new CodexProfile(Guid.NewGuid(), "Slot " + i, Path.Combine(folder.FullName, i.ToString()),
                new string((char)('A' + i), 64))).ToArray(), Guid.NewGuid(), "Manual");
        var clock = new Clock();
        var provider = new FixtureProvider();
        try
        {
            using (var view = new Dashboard(clock))
            {
                var session = new LiveSession(settings, path, clock, provider);
                await view.StartLiveAsync(session);
                Assert.Equal(Visibility.Collapsed, ((UniformGrid)view.FindName("Scenarios")).Visibility);
                Assert.Equal("ЛОКАЛЬНО", view.Resources["DemoLabel"]);
                Assert.All(view.Snapshot()!.Cards, c => Assert.Equal("—", c.Short.Text));
                await view.RefreshLiveAsync();
                Assert.True(session.Complete);
                Assert.Equal(3, provider.Calls);
                Assert.All(view.Snapshot()!.Cards.Take(3), c => Assert.Equal("66%", c.Short.Text));
                Assert.Equal("Нет данных", view.Snapshot()!.Cards[3].Note);
                await session.SetManualAsync(52, 23);
                await view.RefreshLiveAsync();
                Assert.Equal(3, provider.Calls);
                Assert.Equal("52%", view.Snapshot()!.Cards[3].Short.Text);
                Assert.Null(view.Snapshot()!.Cards[3].Short.Deadline);
                Assert.DoesNotContain("Демо", TrayBadge.Read(view.Snapshot()!.Cards[0], false).Tip);
                Preview(view);
                clock.Time = clock.Time.AddMinutes(6);
                Assert.True(session.Due);
                provider.Fault = settings.Codex[1].Key;
                provider.Problem = ReadError.Offline;
                await view.RefreshLiveAsync();
                var cached = view.Snapshot()!.Cards[1];
                Assert.Equal("Нет связи", cached.Note);
                Assert.Contains("Кэш", cached.Source);
                Assert.Equal("66%", cached.Short.Text);
                clock.Time = clock.Time.AddMinutes(2);
                provider.Problem = ReadError.IdentityMismatch;
                await view.RefreshLiveAsync();
                Assert.Equal("—", view.Snapshot()!.Cards[1].Short.Text);
                Assert.Equal("66%", view.Snapshot()!.Cards[0].Short.Text);
                Assert.Equal("52%", view.Snapshot()!.Cards[3].Short.Text);
            }
            using var reopened = new LiveSession(settings, path, clock, provider);
            await reopened.InitializeAsync();
            Assert.Equal(9, provider.Calls);
            Assert.Equal("—", BoardModel.Build(reopened, false, false).Cards[1].Short.Text);
            var manual = reopened.Pools[3];
            Assert.Equal(2, manual.Windows.Length);
            Assert.All(manual.Windows, o => Assert.Equal(Origin.Manual, o.Origin));
            Assert.Equal(23m, manual.Windows.Single(o => o.Change.Key == Demo.Weekly).Change.Remaining);
            clock.Time = clock.Time.AddHours(8);
            Assert.All(BoardModel.Build(reopened, false, false).Cards, c => Assert.Equal("—", c.Short.Text));
            await reopened.RefreshAsync();
            Assert.Equal(12, provider.Calls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            folder.Delete();
        }
    });

    internal static void Preview(Dashboard view, string name = "local-fixture")
    {
        string? folder = Environment.GetEnvironmentVariable("QUOTABAR_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        var size = new Size(492, view.PreferredHeight);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(492, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(file);
    }
}
