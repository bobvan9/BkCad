# BkCad 发布流程（发版三步，缺一不可）

发一版 BkCad = 代码改好 → 打 MSI → **三个下发渠道都同步**。只做 `git push` 和 tag 不算发布完成：客户端检查更新只看下面这三个渠道，GitHub 提交与 tag 只是源码记录。

## 0. 升版本号 + 打包

1. 升版本号（四处 `src\BkCad.App\BkCad.App.csproj` 的 Version / AssemblyVersion / FileVersion / InformationalVersion、`installer\BkCad.Installer.wixproj` 的 `<BkCadVersion>`、README 里的版本号）。
2. 发布并打 MSI（打之前先关掉正在运行的 `BkCad.App.exe`，否则报 MSB3027 / MSB3021）：

```powershell
dotnet publish src\BkCad.App\BkCad.App.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o artifacts/publish/win-x64
dotnet build installer\BkCad.Installer.wixproj -c Release
# 产物：installer\bin\Release\BkCad-<版本>-win-x64-setup.msi
```

3. 算大小与摘要，后面 `latest.json` 要用：

```powershell
$msi = 'D:\DouBaoSource\BkCad\installer\bin\Release\BkCad-<版本>-win-x64-setup.msi'
(Get-Item -LiteralPath $msi).Length
(Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLower()
```

## 1. 提交 + tag + 推送

```powershell
git -c user.name="bobvan9" -c user.email="bobvan9@users.noreply.github.com" commit -F <提交说明文件>
git tag v<版本>
git push origin main
git push origin v<版本>
```

## 2. 公司更新源（客户端首选的镜像）—— `app.bkerp.cn/bkcad/`

- 服务器：`root@120.79.209.224`，SSH 端口 **6000**，密钥 `%USERPROFILE%\.ssh\id_ed25519_bkerp`（无口令，BatchMode 直连）。
- 站点目录：`/srv/app/bkupdates/site`（由 `bkupdates` 容器内的 nginx 提供，`/usr/share/nginx/html`）。
- 做法：把 MSI 传到站点根；`latest.json` 先备份成 `latest.json.before_<版本>` 再覆盖（历史沿用这个命名）；旧版本 MSI 从站点根删掉，只留当前版本。

```powershell
$key="$env:USERPROFILE\.ssh\id_ed25519_bkerp"
scp -P 6000 -i $key <msi> root@120.79.209.224:/srv/app/bkupdates/site/
scp -P 6000 -i $key artifacts\latest.json root@120.79.209.224:/srv/app/bkupdates/site/latest.json
ssh -p 6000 -i $key root@120.79.209.224 "rm -f /srv/app/bkupdates/site/BkCad-<旧版本>-win-x64-setup.msi"
```

`latest.json` 字段与 GitHub Releases 一致：`tag_name` / `name` / `body` / `html_url`（固定 `https://app.bkerp.cn/bkcad/`）/ `intranet_share` / `assets[{name,size,browser_download_url,content_type,digest}]`。

## 3. 内网共享 —— `\\192.168.18.9\Soft\ToolSoft\BkCad`

BK68 可直接写这个共享（`Copy-Item`），取舍同站点一样只留当前版本；`latest.json` 的 `intranet_share` 就指向它，客户端探测到 445 端口会用共享下载（最快）。

## 4. GitHub Release（外网兜底）

- 本机 `git credential` 里存着 `bobvan9` 的 PAT（`ghp_` 开头），直接用它调 API，不需要 `gh`：

```powershell
$cred = "protocol=https`nhost=github.com`n`n" | git credential fill
$token = ($cred | Where-Object { $_ -like 'password=*' }) -replace '^password=',''
# 建 Release（tag 已推过则直接用这个 tag）
# POST https://api.github.com/repos/bobvan9/BkCad/releases
# 传附件（182 MB 用 curl 的 --data-binary）
# POST https://uploads.github.com/repos/bobvan9/BkCad/releases/<id>/assets?name=<msi 文件名>
```

## 5. 发完自检

```powershell
Invoke-WebRequest 'https://app.bkerp.cn/bkcad/latest.json' -UseBasicParsing   # tag_name / assets.size / digest 对上
Invoke-WebRequest 'https://app.bkerp.cn/bkcad/BkCad-<版本>-win-x64-setup.msi' -Method Head -UseBasicParsing  # 200 + Content-Length 一致
Get-ChildItem '\\192.168.18.9\Soft\ToolSoft\BkCad'                            # 只有当前版本 MSI
```

`latest.json` 的 `size` 与 `digest` 必须和实际 MSI 一致，否则 `BKUpdateService` 校验失败会拒绝安装。

## 客户端什么时候升级

自动更新只在进程启动时和每天凌晨 02:00–05:00 的随机时刻触发，走 **内网共享 → app.bkerp.cn → GitHub** 的顺序；所以发完当天夜里公司电脑会自动静默升级，不需要逐台操作。
