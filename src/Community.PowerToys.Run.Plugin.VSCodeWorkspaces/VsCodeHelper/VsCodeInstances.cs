using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace Community.PowerToys.Run.Plugin.VSCodeWorkspaces.VsCodeHelper;

public static class VsCodeInstances
{
    private static readonly string UserAppDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string LocalAppDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string UserProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static List<VsCodeInstance> Instances { get; } = new();

    private static bool IsVsCodeInsidersExecutable(string exePath) =>
        Path.GetFileName(exePath).Contains("Insiders", StringComparison.OrdinalIgnoreCase);

    /// <summary>与 VS Code 一致：<c>%APPDATA%\Code</c> 或 <c>%APPDATA%\Code - Insiders</c>。</summary>
    private static string RoamingAppDataFolderName(string exePath) =>
        IsVsCodeInsidersExecutable(exePath) ? "Code - Insiders" : "Code";

    /// <summary>Scoop 应用目录名：<c>vscode</c> 或 <c>vscode-insiders</c>。</summary>
    private static string ScoopAppFolderName(string exePath) =>
        IsVsCodeInsidersExecutable(exePath) ? "vscode-insiders" : "vscode";

    private static BitmapImage BitmapImageFromFile(string absolutePath)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(absolutePath, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static Bitmap BitmapOverlayToCenter(Bitmap bitmap1, Bitmap overlayBitmap)
    {
        int bitmap1Width = bitmap1.Width;
        int bitmap1Height = bitmap1.Height;
        bitmap1.SetResolution(144, 144);
        using Bitmap overlayBitmapResized = new(overlayBitmap, new System.Drawing.Size(bitmap1Width / 2, bitmap1Height / 2));

        float marginLeft = (float)((bitmap1Width * 0.7) - (overlayBitmapResized.Width * 0.5));
        float marginTop = (float)((bitmap1Height * 0.7) - (overlayBitmapResized.Height * 0.5));

        Bitmap finalBitmap = new(bitmap1Width, bitmap1Height);
        using Graphics g = Graphics.FromImage(finalBitmap);
        g.DrawImage(bitmap1, System.Drawing.Point.Empty);
        g.DrawImage(overlayBitmapResized, marginLeft, marginTop);

        return finalBitmap;
    }

    /// <summary>定位 VS Code / Insiders 安装目录与用户数据目录（与 Cursor 相同布局）。</summary>
    public static void LoadVsCodeInstances()
    {
        Instances.Clear();

        var exeCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string stable = Path.Combine(LocalAppDataPath, "Programs", "Microsoft VS Code", "Code.exe");
        if (File.Exists(stable))
        {
            exeCandidates.Add(Path.GetFullPath(stable));
        }

        string insiders = Path.Combine(LocalAppDataPath, "Programs", "Microsoft VS Code Insiders", "Code - Insiders.exe");
        if (File.Exists(insiders))
        {
            exeCandidates.Add(Path.GetFullPath(insiders));
        }

        foreach (var scoopExe in EnumerateScoopVsCodeExeCandidates())
        {
            exeCandidates.Add(scoopExe);
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var segment in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = segment.Trim();
                if (dir.Length == 0 || !Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var name in new[] { "Code.exe", "code.exe", "Code - Insiders.exe", "code-insiders.exe" })
                {
                    var vsExe = Path.Combine(dir, name);
                    if (File.Exists(vsExe))
                    {
                        exeCandidates.Add(Path.GetFullPath(vsExe));
                    }
                }
            }
        }

        var resolvedExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in exeCandidates)
        {
            var r = ResolveExecutablePath(file);
            if (File.Exists(r))
            {
                resolvedExe.Add(Path.GetFullPath(r));
            }
        }

        foreach (var file in resolvedExe)
        {
            foreach (var instance in TryCreateInstancesForExecutable(file))
            {
                Instances.Add(instance);
            }
        }
    }

    /// <summary>Scoop 常见安装位置（用户目录 / SCOOP 环境变量 / 全局 ProgramData）。</summary>
    private static IEnumerable<string> EnumerateScoopVsCodeExeCandidates()
    {
        var roots = new List<string>();
        if (!string.IsNullOrEmpty(UserProfilePath))
        {
            roots.Add(Path.Combine(UserProfilePath, "scoop"));
        }

        string? scoopEnv = Environment.GetEnvironmentVariable("SCOOP");
        if (!string.IsNullOrEmpty(scoopEnv))
        {
            roots.Add(scoopEnv);
        }

        string globalScoop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop");
        if (Directory.Exists(globalScoop))
        {
            roots.Add(globalScoop);
        }

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var (appDir, exeName) in new[] { ("vscode", "Code.exe"), ("vscode-insiders", "Code - Insiders.exe") })
            {
                string current = Path.Combine(root, "apps", appDir, "current", exeName);
                if (File.Exists(current))
                {
                    yield return Path.GetFullPath(current);
                }
            }
        }
    }

    /// <summary>PATH 里指向的是 shims 下的启动器时，改用 apps\…\current 里的真实可执行文件。</summary>
    private static string ResolveExecutablePath(string file)
    {
        if (!file.Contains("shims", StringComparison.OrdinalIgnoreCase))
        {
            return file;
        }

        foreach (var scoopExe in EnumerateScoopVsCodeExeCandidates())
        {
            if (File.Exists(scoopExe))
            {
                return scoopExe;
            }
        }

        return file;
    }

    private static bool HasVsCodeUserData(string root)
    {
        if (!Directory.Exists(root))
        {
            return false;
        }

        if (File.Exists(Path.Combine(root, "storage.json")))
        {
            return true;
        }

        string globalStorage = Path.Combine(root, "User", "globalStorage");
        if (File.Exists(Path.Combine(globalStorage, "state.vscdb")))
        {
            return true;
        }

        if (File.Exists(Path.Combine(globalStorage, "storage.json")))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 同一 Code.exe 可能对应多套用户数据：Scoop 的 <c>current\data\user-data</c>、<c>%APPDATA%\Code</c>、<c>persist\vscode</c> 等。
    /// 按顺序全部纳入并去重。
    /// </summary>
    private static List<string> EnumerateVsCodeAppDataRoots(string installDir, string executablePath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();

        void AddIfHasData(string? root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            string full = Path.GetFullPath(root);
            if (!HasVsCodeUserData(full) || !seen.Add(full))
            {
                return;
            }

            list.Add(full);
        }

        AddIfHasData(Path.Combine(UserAppDataPath, RoamingAppDataFolderName(executablePath)));

        string portableUserData = Path.Join(installDir, "data", "user-data");
        AddIfHasData(portableUserData);

        string scoopFolder = ScoopAppFolderName(executablePath);
        foreach (var scoopRoot in new[] { Path.Combine(UserProfilePath, "scoop"), Environment.GetEnvironmentVariable("SCOOP") }.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string persist = Path.Combine(scoopRoot!, "persist", scoopFolder);
            AddIfHasData(persist);

            string persistUserData = Path.Combine(persist, "data", "user-data");
            AddIfHasData(persistUserData);
        }

        string globalPersist = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop", "persist", scoopFolder);
        AddIfHasData(globalPersist);

        if (list.Count > 0)
        {
            return list;
        }

        list.Add(ResolveVsCodeAppDataRootFallback(installDir, executablePath));
        return list;
    }

    private static string ResolveVsCodeAppDataRootFallback(string installDir, string executablePath)
    {
        string portableData = Path.Join(installDir, "data");
        string portableUserData = Path.Join(portableData, "user-data");
        if (Directory.Exists(portableData) && Directory.Exists(portableUserData) && HasVsCodeUserData(portableUserData))
        {
            return portableUserData;
        }

        string roamingDefault = Path.Combine(UserAppDataPath, RoamingAppDataFolderName(executablePath));
        if (HasVsCodeUserData(roamingDefault))
        {
            return roamingDefault;
        }

        string scoopFolder = ScoopAppFolderName(executablePath);
        foreach (var scoopRoot in new[] { Path.Combine(UserProfilePath, "scoop"), Environment.GetEnvironmentVariable("SCOOP") }.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string persist = Path.Combine(scoopRoot!, "persist", scoopFolder);
            if (HasVsCodeUserData(persist))
            {
                return persist;
            }

            string persistUserData = Path.Combine(persist, "data", "user-data");
            if (HasVsCodeUserData(persistUserData))
            {
                return persistUserData;
            }
        }

        string globalPersist = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop", "persist", scoopFolder);
        if (HasVsCodeUserData(globalPersist))
        {
            return globalPersist;
        }

        if (Directory.Exists(portableUserData))
        {
            return portableUserData;
        }

        if (Directory.Exists(roamingDefault))
        {
            return roamingDefault;
        }

        return roamingDefault;
    }

    private static string GetStableShortId(string exePath)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(exePath));
        return Convert.ToHexString(bytes.AsSpan(0, 8));
    }

    private static IEnumerable<VsCodeInstance> TryCreateInstancesForExecutable(string file)
    {
        if (!File.Exists(file))
        {
            yield break;
        }

        string iconDir = Path.GetDirectoryName(file.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty;
        var appDataRoots = EnumerateVsCodeAppDataRoots(iconDir, file);
        string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;

        using Icon? vsIcon = Icon.ExtractAssociatedIcon(file);
        if (vsIcon is null)
        {
            yield break;
        }

        string cacheDir = Path.Combine(pluginDir, "IconCache");
        Directory.CreateDirectory(cacheDir);
        string id = GetStableShortId(file);
        string wsIcoPath = Path.Combine(cacheDir, $"{id}.ws.png");
        string rmIcoPath = Path.Combine(cacheDir, $"{id}.remote.png");

        BitmapImage workspaceBitmap;
        BitmapImage remoteBitmap;
        string workspaceIcoPathForResult;
        string remoteIcoPathForResult;

        try
        {
            string folderPng = Path.Join(pluginDir, "Images", "folder.png");
            string monitorPng = Path.Join(pluginDir, "Images", "monitor.png");

            using var vsIconBitmap = vsIcon.ToBitmap();
            if (File.Exists(folderPng) && File.Exists(monitorPng))
            {
                using var folderIcon = (Bitmap)Image.FromFile(folderPng);
                using var bitmapFolderIcon = BitmapOverlayToCenter(folderIcon, vsIconBitmap);
                using var monitorIcon = (Bitmap)Image.FromFile(monitorPng);
                using var bitmapMonitorIcon = BitmapOverlayToCenter(monitorIcon, vsIconBitmap);
                bitmapFolderIcon.Save(wsIcoPath, ImageFormat.Png);
                bitmapMonitorIcon.Save(rmIcoPath, ImageFormat.Png);
                workspaceBitmap = BitmapImageFromFile(wsIcoPath);
                remoteBitmap = BitmapImageFromFile(rmIcoPath);
            }
            else
            {
                using (var wsBmp = (Bitmap)vsIconBitmap.Clone())
                using (var rmBmp = (Bitmap)vsIconBitmap.Clone())
                {
                    wsBmp.Save(wsIcoPath, ImageFormat.Png);
                    rmBmp.Save(rmIcoPath, ImageFormat.Png);
                }

                workspaceBitmap = BitmapImageFromFile(wsIcoPath);
                remoteBitmap = BitmapImageFromFile(rmIcoPath);
            }

            workspaceIcoPathForResult = wsIcoPath;
            remoteIcoPathForResult = rmIcoPath;
        }
        catch
        {
            string dark = Path.Combine(pluginDir, "Images", "vscode.dark.png");
            string light = Path.Combine(pluginDir, "Images", "vscode.light.png");
            if (!File.Exists(dark))
            {
                yield break;
            }

            workspaceBitmap = BitmapImageFromFile(dark);
            remoteBitmap = File.Exists(light) ? BitmapImageFromFile(light) : workspaceBitmap;
            workspaceIcoPathForResult = dark;
            remoteIcoPathForResult = File.Exists(light) ? light : dark;
        }

        foreach (string appData in appDataRoots)
        {
            yield return new VsCodeInstance
            {
                ExecutablePath = file,
                AppData = appData,
                WorkspaceIcoPath = workspaceIcoPathForResult,
                RemoteIcoPath = remoteIcoPathForResult,
                WorkspaceIconBitMap = workspaceBitmap,
                RemoteIconBitMap = remoteBitmap,
            };
        }
    }
}
