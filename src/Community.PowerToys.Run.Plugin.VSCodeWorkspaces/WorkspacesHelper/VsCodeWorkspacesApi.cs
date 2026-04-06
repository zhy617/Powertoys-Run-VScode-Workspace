using System.IO;
using System.Text.Json;
using Community.PowerToys.Run.Plugin.VSCodeWorkspaces.VsCodeHelper;
using Microsoft.Data.Sqlite;
using Wox.Plugin.Logger;

namespace Community.PowerToys.Run.Plugin.VSCodeWorkspaces.WorkspacesHelper;

public sealed class VsCodeWorkspacesApi
{
    private VsCodeWorkspace? ParseUriAndAuthority(string uri, string? authority, VsCodeInstance vsInstance, bool isWorkspace = false)
    {
        if (uri is null)
        {
            return null;
        }

        if (!WorkspaceUriCore.TryCreateWorkspace(uri, authority, isWorkspace, out var parts, out _))
        {
            return null;
        }

        return new VsCodeWorkspace
        {
            Path = uri,
            RemoteAuthority = parts!.RemoteAuthority,
            WorkspaceType = parts.WorkspaceType,
            RelativePath = parts.RelativePath,
            FolderName = parts.FolderName,
            ExtraInfo = parts.ExtraInfo,
            WorkspaceEnvironment = parts.WorkspaceEnvironment,
            VsCodeInstance = vsInstance,
        };
    }

    public List<VsCodeWorkspace> Workspaces
    {
        get
        {
            var results = new List<VsCodeWorkspace>();

            foreach (var vsInstance in VsCodeInstances.Instances)
            {
                var batch = new List<VsCodeWorkspace>();

                var stateDb = Path.Combine(vsInstance.AppData, "User", "globalStorage", "state.vscdb");

                foreach (var storageJson in GetVsCodeStorageJsonFilePaths(vsInstance.AppData))
                {
                    batch.AddRange(GetWorkspacesInJson(vsInstance, storageJson));
                }

                if (File.Exists(stateDb))
                {
                    batch.AddRange(GetWorkspacesInVscdb(vsInstance, stateDb));
                }

                batch.AddRange(GetWorkspacesFromWorkspaceStorage(vsInstance));
                results.AddRange(batch);
            }

            var globalKnownSshHosts = CollectKnownSshHostAliases(results);
            foreach (var vsInstance in VsCodeInstances.Instances)
            {
                results.AddRange(GetWorkspacesFromOpenSshConfig(vsInstance, globalKnownSshHosts));
            }

            return results;
        }
    }

    private static HashSet<string> CollectKnownSshHostAliases(IEnumerable<VsCodeWorkspace> workspaces)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in workspaces)
        {
            if (w.WorkspaceEnvironment != WorkspaceEnvironment.RemoteSSH)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(w.ExtraInfo))
            {
                known.Add(w.ExtraInfo);
            }

            string? fromUri = ParseAuthority.TryGetHostNameFromVscodeRemoteFolderUri(w.Path);
            if (!string.IsNullOrEmpty(fromUri))
            {
                known.Add(fromUri);
            }
        }

        return known;
    }

    /// <summary>
    /// 与 VS Code 一致：主文件在 <c>User/globalStorage/storage.json</c>；部分便携/旧版在数据根目录的 <c>storage.json</c>。
    /// </summary>
    private static IEnumerable<string> GetVsCodeStorageJsonFilePaths(string appDataRoot)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[]
        {
            Path.Combine(appDataRoot, "User", "globalStorage", "storage.json"),
            Path.Combine(appDataRoot, "storage.json"),
        })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            string full = Path.GetFullPath(candidate);
            if (seen.Add(full))
            {
                yield return candidate;
            }
        }
    }

    private List<VsCodeWorkspace> GetWorkspacesInJson(VsCodeInstance vsInstance, string filePath)
    {
        var storageFileResults = new List<VsCodeWorkspace>();

        string fileContent = File.ReadAllText(filePath);

        try
        {
            var storageFile = JsonSerializer.Deserialize<VSCodeStorageFile>(fileContent);
            if (storageFile is null)
            {
                return storageFileResults;
            }

            if (storageFile.OpenedPathsList is not null)
            {
                if (storageFile.OpenedPathsList.Workspaces3 is not null)
                {
                    foreach (var workspaceUri in storageFile.OpenedPathsList.Workspaces3)
                    {
                        var workspace = ParseUriAndAuthority(workspaceUri, null, vsInstance);
                        if (workspace != null)
                        {
                            storageFileResults.Add(workspace);
                        }
                    }
                }

                AppendWorkspacesFromWorkspaceEntries(storageFileResults, storageFile.OpenedPathsList.Entries, vsInstance);
            }

            if (storageFile.BackupWorkspaces is not null)
            {
                AppendWorkspacesFromWorkspaceEntries(storageFileResults, storageFile.BackupWorkspaces.Folders, vsInstance);
                AppendWorkspacesFromWorkspaceEntries(storageFileResults, storageFile.BackupWorkspaces.Workspaces, vsInstance);
            }
        }
        catch (Exception ex)
        {
            Log.Exception($"Failed to deserialize {filePath}", ex, GetType());
        }

        return storageFileResults;
    }

    private void AppendWorkspacesFromWorkspaceEntries(
        List<VsCodeWorkspace> storageFileResults,
        IEnumerable<WorkspaceEntry>? entries,
        VsCodeInstance vsInstance)
    {
        if (entries is null)
        {
            return;
        }

        foreach (var entry in entries.Where(x => x != null))
        {
            bool isWorkspaceFile = false;
            var uri = entry.FolderUri;
            if (entry.Workspace?.ConfigPath is not null)
            {
                isWorkspaceFile = true;
                uri = entry.Workspace.ConfigPath;
            }

            if (uri is null)
            {
                continue;
            }

            var workspace = ParseUriAndAuthority(uri, entry.RemoteAuthority, vsInstance, isWorkspaceFile);
            if (workspace != null)
            {
                if (!string.IsNullOrWhiteSpace(entry.Label))
                {
                    workspace.WorkspaceListLabel = entry.Label.Trim();
                }

                storageFileResults.Add(workspace);
            }
        }
    }

    private List<VsCodeWorkspace> GetWorkspacesInVscdb(VsCodeInstance vsInstance, string filePath)
    {
        var dbFileResults = new List<VsCodeWorkspace>();
        SqliteConnection? sqliteConnection = null;

        try
        {
            sqliteConnection = new SqliteConnection($"Data Source={filePath};Mode=ReadOnly;");
            sqliteConnection.Open();

            if (sqliteConnection.State != System.Data.ConnectionState.Open)
            {
                return dbFileResults;
            }

            using var cmd = sqliteConnection.CreateCommand();
            cmd.CommandText = "SELECT value FROM ItemTable WHERE key LIKE 'history.recentlyOpenedPathsList'";

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return dbFileResults;
            }

            string entries = reader.GetString(0);
            if (string.IsNullOrEmpty(entries))
            {
                return dbFileResults;
            }

            var vscodeStorageEntries = JsonSerializer.Deserialize<StorageEntries>(entries);
            if (vscodeStorageEntries?.Entries is null)
            {
                return dbFileResults;
            }

            foreach (var entry in vscodeStorageEntries.Entries.Where(x => x != null))
            {
                bool isWorkspaceFile = false;
                var uri = entry.FolderUri;
                if (entry.Workspace?.ConfigPath is not null)
                {
                    isWorkspaceFile = true;
                    uri = entry.Workspace.ConfigPath;
                }

                if (uri is null)
                {
                    continue;
                }

                var workspace = ParseUriAndAuthority(uri, entry.RemoteAuthority, vsInstance, isWorkspaceFile);
                if (workspace != null)
                {
                    if (!string.IsNullOrWhiteSpace(entry.Label))
                    {
                        workspace.WorkspaceListLabel = entry.Label.Trim();
                    }

                    dbFileResults.Add(workspace);
                }
            }
        }
        catch (Exception e)
        {
            Log.Exception($"Failed to retrieve workspaces from db: {filePath}", e, GetType());
        }
        finally
        {
            sqliteConnection?.Close();
        }

        return dbFileResults;
    }

    private List<VsCodeWorkspace> GetWorkspacesFromWorkspaceStorage(VsCodeInstance vsInstance)
    {
        var list = new List<VsCodeWorkspace>();
        var baseDir = Path.Combine(vsInstance.AppData, "User", "workspaceStorage");
        if (!Directory.Exists(baseDir))
        {
            return list;
        }

        foreach (var dir in Directory.EnumerateDirectories(baseDir))
        {
            var wsJson = Path.Combine(dir, "workspace.json");
            if (!File.Exists(wsJson))
            {
                continue;
            }

            try
            {
                string json = File.ReadAllText(wsJson);
                var model = JsonSerializer.Deserialize<WorkspaceStorageRoot>(json);
                if (model is null)
                {
                    continue;
                }

                bool isWorkspaceFile = false;
                string? uri = model.Folder;
                if (model.Workspace?.ConfigPath is not null)
                {
                    isWorkspaceFile = true;
                    uri = model.Workspace.ConfigPath;
                }

                if (uri is null)
                {
                    continue;
                }

                var workspace = ParseUriAndAuthority(uri, model.RemoteAuthority, vsInstance, isWorkspaceFile);
                if (workspace != null)
                {
                    list.Add(workspace);
                }
            }
            catch (Exception ex)
            {
                Log.Exception($"Failed to read workspace storage {wsJson}", ex, GetType());
            }
        }

        return list;
    }

    /// <summary>
    /// <c>~/.ssh/config</c> 里配置的 Host 在「尚未用 VS Code 打开过远程文件夹」时不会出现在 workspaceStorage / 历史中；
    /// 为每个尚未出现的别名补一条可启动的 <c>vscode-remote://</c> 项。
    /// </summary>
    private List<VsCodeWorkspace> GetWorkspacesFromOpenSshConfig(VsCodeInstance vsInstance, HashSet<string> globalKnownSshHosts)
    {
        var list = new List<VsCodeWorkspace>();

        IReadOnlyList<string> aliases;
        try
        {
            aliases = SshConfigReader.EnumerateHostAliasesFromDefaultConfig();
        }
        catch
        {
            return list;
        }

        foreach (var alias in aliases)
        {
            if (globalKnownSshHosts.Contains(alias))
            {
                continue;
            }

            string uri = SshRemoteUriBuilder.BuildFolderUri(alias, "/");
            var workspace = ParseUriAndAuthority(uri, null, vsInstance, false);
            if (workspace == null)
            {
                continue;
            }

            workspace.IsFromSshConfigOnly = true;
            list.Add(workspace);
            globalKnownSshHosts.Add(alias);
        }

        return list;
    }
}
