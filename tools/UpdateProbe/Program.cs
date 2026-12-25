using Velopack;
using Velopack.Sources;

// Test only. Run inside a disposable copy of the portable ZIP with a synthetic older version.
VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
var root = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!;
if (!File.Exists(Path.Combine(root.FullName, ".portable")) || args.Length != 1)
    return 2;
var manager = args[0] == "--github"
    ? new UpdateManager(new GithubSource("https://github.com/kvlchkkk/QuotaBar", null, false))
    : new UpdateManager(new SimpleFileSource(new DirectoryInfo(args[0])));
if (!manager.IsInstalled || !manager.IsPortable || manager.CurrentVersion?.ToString() != "0.0.1")
    return 3;
var release = await manager.CheckForUpdatesAsync();
if (release == null) return 4;
await manager.DownloadUpdatesAsync(release);
if (manager.UpdatePendingRestart is not { } package) return 5;
manager.WaitExitThenApplyUpdates(package, true, false, []);
return 0;
