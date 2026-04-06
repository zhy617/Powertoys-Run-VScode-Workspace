# 编译

```shell
# 在仓库根目录
dotnet build VSCodeWorkspaces.sln -c Release
```

## x64

```shell
dotnet build VSCodeWorkspaces.sln -c Release -p:Platform=x64
```

输出 DLL 在 `bin\<平台>\Release\` 下（例如 `x64\Release` 或 `ARM64\Release`）。

# 打包

## Windows

将各平台的 Release 输出打包到 `dist`：

```powershell
# 仅打包（需已先完成 Release 构建；此时 zip 名里的版本与 plugin.json 可能不一致）
.\scripts\pack-dist.ps1 -Version 1.0.0

# 推荐：先把 plugin.json 的 Version 写成与 -Version 一致并编译，再打包
# 或使用 -Build：脚本会先写入 plugin.json 的 Version，再执行 x64/ARM64 Release 构建，最后打 zip
.\scripts\pack-dist.ps1 -Version 1.0.0 -Build
```

`-Version` 在使用 **`-Build`** 时会同步到 `src\Community.PowerToys.Run.Plugin.VSCodeWorkspaces\plugin.json`，这样 PowerToys 里显示的插件版本与发布 zip 文件名一致。

生成 SHA256：

```powershell
Get-ChildItem .\dist\* | ForEach-Object {
  $h = Get-FileHash $_.FullName -Algorithm SHA256
  "$($h.Hash)  $($_.Name)"
} | Set-Content .\dist\SHA256SUMS.txt
```

# Release

## Windows

```powershell
$VERSION = "v1.1.0"
gh release create $VERSION `
  --title "$VERSION" `
  --notes-file .\scripts\RELEASE_NOTES.md `
  .\dist\*
```

（需已安装 [GitHub CLI](https://cli.github.com/) 并完成 `gh auth login`；`RELEASE_NOTES.md` 需自行准备。）
