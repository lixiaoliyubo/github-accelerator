# GitHub 加速器 使用说明

一个双击就能用的 GitHub 加速小工具：不用装软件、不用开代理，只改本机 hosts 里带标记的那几行，随时可还原。全程多线程并行，整轮扫描约 5 秒。

> 解决的是「域名解析到了连不上的服务器」这一类问题。国际出口本身拥塞、GitHub 整站被传输层限制的情况，hosts 无能为力。

## 一、它解决什么问题

国内访问 github.com 经常卡住或直接超时，原因多半不是网速，而是 DNS 把域名解析到了不可达或绕远的 IP。这个工具做的事就是把域名指向「当下实测最快、且证书校验通过」的那台服务器。

## 二、工作流程

1. **DoH 解析**：14 个域名同时用线程池查（阿里 DNS + 腾讯 DNS 优先，命中就不等 Cloudflare / Google 这两个常被墙的源），绕开本地 DNS 可能被污染的结果；再补入 GitHub 官方网段的兜底 IP 池，防止 DoH 只返回国内就近却连不上的节点。
2. **多线程并行测速**：所有候选 IP 去重后丢进线程池并发建 TCP 443 连接，记录握手延迟，取最快的几个。
3. **证书校验**：按域名并行做真实 TLS 握手，确认服务器证书里确实包含该域名（如 `github.com`、`*.githubusercontent.com`）。校验不通过的 IP 一律弃用，避免「加速后反而打不开」。
4. **写入 hosts**：只在自己维护的 `# === GitHub Accelerator START/END ===` 区块内追加记录，原有内容一行不动；写入前自动备份到程序目录。
5. **刷新 DNS**：执行 `ipconfig /flushdns`，并实测 `github.com` 与 `raw.githubusercontent.com` 是否恢复正常。

覆盖 14 个域名：主站、API、代码下载、raw 文件、Release 资源、LFS 媒体、Gist、头像、Issue 图片、静态资源。

## 三、怎么用

### 1. exe（推荐）

双击 `dist\GitHub加速器.exe`（桌面快捷方式同名），首次会弹 UAC，选「是」，然后在菜单里按 `1`。

| 序号 | 作用 |
| --- | --- |
| `1` | 一键加速：测速 + 写入 hosts + 刷新 DNS |
| `2` | 仅测速：只看各域名最优 IP 与延迟，不改系统 |
| `3` | 恢复默认：清掉本工具写的记录，hosts 回到原样 |
| `4` | 查看当前加速状态：列出已生效 IP 并复测延迟 |
| `5` | 检查更新：对比最新发行版，发现新版本可一键下载替换 |
| `6` | 守护模式：hosts 被 VPN 等软件改写后 15 秒内自动恢复 |
| `0` | 退出 |

### 2. 源码脚本

```powershell
# 交互菜单
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\GitHubAccelerator.ps1

# 只测速
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\GitHubAccelerator.ps1 -SpeedTestOnly

# 静默一键加速（已提权时）
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\GitHubAccelerator.ps1 -Auto
```

或直接双击根目录的 `一键加速.bat`（内部会自行提权）。

### 3. 开机自动加速

计划任务里程序填 `powershell.exe`，参数填：

```
-NoProfile -ExecutionPolicy Bypass -File "E:\GitHub加速器\src\GitHubAccelerator.ps1" -Auto
```

勾选「使用最高权限运行」。

## 四、注意事项

- 加速后浏览器、VS Code、Git 若仍慢，**完全退出重开**——它们会缓存 DNS。
- 效果不理想就再跑一次 `1`，网络状况变化后会选出不同的 IP；或按 `3` 完全还原。
- 公司电脑若被安全软件锁定 hosts，写入会失败，此时工具会提示错误。
- 本工具不改系统代理、不装服务、不常驻后台，删掉文件夹即彻底清除（hosts 里的记录请先用 `3` 清掉）。

## 五、目录结构

```
GitHub加速器/
├─ dist/GitHub加速器.exe     编译好的成品（推荐分发这个）
├─ src/GitHubAccelerator.ps1 主逻辑：解析、测速、证书校验、hosts 读写
├─ src/Launcher.cs           exe 启动器：内嵌脚本、释放到本地后拉起 PowerShell
├─ src/app.manifest          申请管理员权限
├─ assets/app.ico            程序图标
├─ build/build.ps1           一键编译
└─ 一键加速.bat              源码方式启动入口
```

## 六、自己编译

依赖 .NET Framework 4.x 自带的 `csc.exe`，无需安装 SDK：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build.ps1
```

产物为 `dist\GitHub加速器.exe`（约 200 KB，脚本已内嵌，可单文件分发）。

## 七、实现要点

- 脚本文件必须以 **UTF-8 带 BOM** 保存，否则 Windows PowerShell 5.1 会按 GBK 解析导致中文乱码。
- hosts 区块用开始/结束标记包裹，正则匹配删除，避免误删系统原有内容。
- 证书校验用 `SslStream` + SAN 通配符匹配，是「不写坏」的关键一步。

## 八、自动检查更新

每次打开工具都会在 3 秒内静默查一次发行版（先问 Gitee，失败再回退 GitHub），有新版就在菜单上方黄字提示，按 `5` 查看更新内容并一键升级。

- 升级流程：下载新 exe → 退出 → 后台小脚本等进程结束后替换本体 → 自动重新打开
- 以脚本方式运行时（没有 exe 路径）不替换本体，只把新文件下到 `%TEMP%\GitHubAcceleratorUpdate`
- 命令行单独检查：`powershell -NoProfile -ExecutionPolicy Bypass -File .\src\GitHubAccelerator.ps1 -CheckUpdate`

## 九、守护模式（hosts 反复被改写怎么办）

有 VPN / 加速器（例如 LetsVPN、各类 hosts 工具）会自己重算整份 hosts，把本工具的区块直接清掉——表现就是「工具说写好了、浏览器还是打不开」。开启守护后：

- 后台隐藏进程每 15 秒检查一次，发现区块被删或 IP 被改就按缓存立即恢复，并 `ipconfig /flushdns`
- 自动注册登录自启（计划任务 `GitHubAcceleratorWatchdog`），重启后继续守护
- 日志：`%LOCALAPPDATA%\GitHubAccelerator\watchdog.log`
- 菜单 `6` 可开关；执行 `1` 一键加速时如果发现刚写的记录被立刻改掉，会自动开启守护并提示

## 十、自动发行

- **CI 发版（主路径）**：推一个 `v*` tag，`.github/workflows/release.yml` 会在 windows-latest 上编译 exe、打包 zip、创建 Release 并附上产物，同时自动生成 Release Notes。
- **一键双端发版**：`.\build\release.ps1 -Version 1.2.1` 一条命令完成改版本号 → 编译 → 提交 → 打 tag → 推 GitHub/Gitee → 等 Actions 产出 Release → 建 Gitee 发行版并上传 exe。
- 令牌优先读环境变量 `GITHUB_TOKEN` / `GITEE_TOKEN`，否则从本机 `accounts.md` 里取，**不会写进仓库**；推送同样走一次性含令牌 URL，`git remote` 保持为空。

## 十一、许可

本项目以 **MIT License** 开源，可自由使用、修改、分发与商用，详见 [LICENSE](LICENSE)。图标为自有品牌素材。
