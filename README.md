# GitHub 加速器

双击打开、点一个按钮，就能在国内网络下正常打开 `github.com`、看仓库、下载 Release、推代码的 Windows 小工具。

**Windows 桌面版**，450×570 紧凑窗口，一套明色 + 一套暗色，默认明色，顶栏右上角一个按钮随时切换。中央一颗能量球，启动/停止按钮就在球心（盘面色随状态变），球底一汪真实水面持续翻涌，整窗铺一层动态星空（星点闪烁 + 缓慢漂移 + 不定时划过流星），外圈弧光、轨道光点、漂浮粒子跟着状态呼吸。单文件自包含 exe（约 69 MB，内置 .NET 运行时），目标机器不需要装 .NET、不需要装 Python、不需要配环境，双击就能用。

![界面（明色）](assets/screenshot.png)

![界面（暗色）](assets/screenshot-dark.png)

版本演进见 [CHANGELOG.md](CHANGELOG.md)。

---

## 它解决什么问题

国内直连 `github.com` 常见的表现是连接超时、页面打不开、`git clone` 卡在 `Receiving objects`。这个工具不需要改 hosts、不需要装 VPN、不需要代理客户端，点一下按钮就把 GitHub 恢复正常访问，关掉窗口自动还原，不留痕迹。

## 界面

两套主题共用同一套布局，只换配色：明色是白底卡片 + 深蓝字，暗色是深空底 + 浅字；顶栏右上角的 ☀ / ☾ 按钮点一下就切，选择会记住，下次打开还是上次那套。

主视觉是一颗能量球，其余元素围着它排布：

- **球体**：径向渐变球心 + 球内一层微光星点（随机闪烁），底部一圈反色光晕做玻璃球质感；
- **球内水面**：水面铺在球体下部（约占球体四成高，边界就是球体本身的那圈细环，里面不再套额外的圆），实拍质感的水纹贴图两层轻微反向漂移 + 水面起伏，水线压一条软白泡沫带；未启动是靛蓝水色、加速中换成薄荷青水色，明暗两套主题各有一版水色；
- **动态星空**：整窗铺 160～200 颗星（明色是天蓝灰点、暗色是白色星点），各自节奏闪烁 + 极慢漂移，另插几颗十字光芒星，每十来秒不定时划一颗流星；
- **外圈**：一圈粗渐变主环紧贴球体，外面是一整条由程序生成的外环带——六道粗细与虚线节奏各不相同的弧光（每道转速、正反转都不一样）、四道刻度虚线环、三圈柔光（其中两圈是薄环形光带，错开周期呼吸），所有弧光的光色都跟着状态色走；明色主题先压回状态色再降透明度，暗色主题提亮，两套主题都能看清；
- **轨道光点**：九颗贴图光点在九个半径、九个周期、两个方向上绕球转（含贴球的小火花、对置双光点、外圈两颗大光点），加速时整体转得更快；
- **漂浮粒子**：40 颗小光点从底部缓慢上浮 + 横向漂移 + 忽明忽暗，加速时更亮（明色主题下换成深蓝灰实心点，浅底上也能看见）；
- **状态配色**：未启动是靛蓝、加速中是薄荷青、等待授权是琥珀金、失败才是红色；盘心按钮的底色、描边和球底水色跟着一起换；切换瞬间还会有一圈扩散涟漪；
- **背景**：整窗一张底图铺满（连标题栏区域一起），12 px 圆角外壳裁切，四周留有 18 px 透明边距承载柔和投影；暗色是深空青蓝图（青蓝星云 + 散落星点 + 底部向消失点收拢的透视网格），明色是白昼版（浅冷白薄雾 + 极淡网格）；球体后方一团中心光核；标题栏底色半透明让底图透上来、底部压一条细线分出层级；

球内就是唯一的按钮：未启动写「启动」，加速中写「停止」，启动中写「启动中」，需要授权写「授权」，出错写「重试」；盘面色跟着状态换，一眼能看出现在处在哪一态。顶栏只留产品名与窗口按钮，不显示状态条，也不设底部运行日志区；端口、出口 IP 与转发量在设置页「运行状态」卡片里查看，详细转发记录在 `%LOCALAPPDATA%\GitHubAccelerator\serve.log`。设置页滚动条是细杆圆角样式（4.5 px 半透明青蓝滑块，悬停加宽变亮，轨道只有一条 3 px 暗线），不再用系统默认滚动条。

![加速中](assets/screenshot-run.png)

主界面只留盘心一个动作，其余收进右上角的三个图标：

| 位置 | 内容 | 作用 |
| --- | --- | --- |
| 盘心按钮 | 启动 | 准备证书 → 测速选最优 IP → 启动本地代理 → 下发系统代理；过程中变「启动中」并禁用 |
| 盘心按钮 | 停止 | 同一个按钮切成青绿调，关闭本地代理，并把系统代理还原成加速前的样子 |
| 右上角 ☀ / ☾ | 主题 | 明色 ↔ 暗色即时切换，选择记在本机，下次打开沿用 |
| 右上角 ⚙ | 设置 | 打开设置页（开关、运行状态、维护、关于） |
| 右上角 ⋯ | 更多操作 | 下拉菜单：打开 GitHub、重新测速、复制镜像命令、检查更新、使用说明、恢复默认 |

![更多操作菜单](assets/screenshot-menu.png)

### 设置页

点右上角 ⚙ 会切到独立的设置页（同窗口内切页，不是弹窗），六张卡片：

- **启动与通道**：开机自动加速、git 走镜像克隆/拉取，两个开关；
- **外观**：深色主题，关掉就是明色（顶栏 ☀/☾ 也能随时切）；
- **窗口与托盘**：关闭窗口时收到托盘，默认开启，关掉就是关窗即退出并还原代理；
- **运行状态**：本地代理端口、当前出口 IP、本次已转发，每秒实时刷新；
- **维护**：重新测速、打开数据目录、恢复默认（停代理 + 清系统代理 + 清 hosts 残留 + 移除 git 镜像与开机自启）；
- **关于**：版本号、检查更新、使用说明、开源仓库（GitHub / Gitee 一键打开）。

![设置页](assets/screenshot-settings.png)


## 关窗与托盘

默认开着「关闭窗口时收到托盘」：点右上角 ✕ 只是把窗口收进右下角通知区，**加速不停、代理不动**，再点托盘图标（或双击桌面快捷方式）就能把窗口叫回来。

- 托盘图标左键 = 打开主界面；右键 = 自绘的小菜单（显示主界面 / 开始或停止加速 / 退出）；
- 只有托盘菜单里的「退出」（或把设置里那个开关关掉后关窗）才真正结束进程：停代理、还原系统代理、注销开机自启；
- 通知区图标被折叠进「^」溢出区是 Windows 的默认收纳规则，点开溢出区就能看到，程序无法强制让它常显。

## 关闭即还原

加速时会临时改系统代理设置，所以程序在第一次加速前先把原来的设置**快照**下来（`%LOCALAPPDATA%\GitHubAccelerator\proxy-original.txt`）：

- 点「停止加速」、用托盘菜单「退出」，或在设置里关掉「关闭窗口时收到托盘」后关窗，都会把 `AutoConfigURL` / `ProxyEnable` / `ProxyServer` 精确还原成加速前的值；
- 进程被强杀、断电等异常退出后，下次启动会检测到「PAC 指向一个已经不存在的本地端口」，自动还原为直连，不会把浏览器卡死；
- 只有点「恢复默认」才会彻底清掉，并连快照一起删除。

## 系统要求

| 项 | 要求 |
| --- | --- |
| 系统 | Windows 10 / Windows 11（x64）；不支持 ARM64、不支持 Win7/8 |
| 运行时 | 无需安装，exe 自带 .NET 8 运行时（自包含单文件），**不用装 .NET、不用装 VC++ 运行库、不用解压安装** |
| 权限 | **双击即用**：程序以普通权限启动，任何账户都能打开界面；只有「首次装本机根证书」这一步会弹一次 UAC，装过之后换任何账户、任何机器（同一台）都直接加速，不再提权 |
| 网络 | 需要能访问 `github.com` 之外的公网（用于 DNS-over-HTTPS 解析与 IP 测速），企业代理/强制 DNS 环境可能受限 |
| 浏览器 | Chrome / Edge / Firefox 均可；加速后需完全重启浏览器一次 |

## 快速开始

1. 到 [Releases](https://github.com/lixiaoliyubo/github-accelerator/releases) 下载 `GitHubAccelerator.exe`（Gitee 发行版里 `GitHub加速器.exe` 是同一个文件）；
2. 直接双击 —— 不用安装、不用解压、不会提示缺少运行时，界面立刻出来；
3. 点 **启动加速**：第一次会弹一次 UAC（只为了把根证书装进系统信任列表），点「是」，之后程序自动以管理员身份重新拉起并开始加速；
4. **首次使用后请完全关闭浏览器再打开**（让浏览器重新读取系统代理与证书）；
5. 之后直接访问 `https://github.com/` 即可。下次再点启动不会再弹 UAC。

## 常见问题

**点完还是打不开？**
先彻底退出浏览器（任务管理器里确认没有残留进程）再打开；若仍不行，点右上角「⋯」→「重新测速」重选一次 IP。设置页「运行状态」卡片显示当前出口 IP 与本地代理端口，详细测速与转发记录在 `%LOCALAPPDATA%\GitHubAccelerator\serve.log`。

**会提示证书不受信任吗？**
不会。程序自动生成一张只覆盖 GitHub 域名的本地证书，并把根证书装进「受信任的根证书颁发机构」。Chrome / Edge / Firefox 均可直接通过；个别命令行工具（如 curl 的 Schannel 后端）会因为自建根证书没有吊销列表而报 `CRYPT_E_NO_REVOCATION_CHECK`，属于工具侧的严格策略，不影响浏览器。

**会不会影响正常上网？**
不会。代理只接管 `github.com`、`api.github.com`、`codeload.github.com`、`*.githubusercontent.com`、`github.githubassets.com` 这些域名，其余流量直连。

**双击没反应 / 点启动弹 UAC 是出错了吗？**
都不是。双击一定会出界面（程序以普通权限运行，不再一启动就弹 UAC）；只有在「当前账户不是管理员」且「本机根证书还没装过」时，点启动才会弹一次 UAC 去装证书，这是唯一需要管理员的一步。如果点了 UAC 的「否」，界面会停在「待授权」并提示原因，再点一次启动会重新弹窗。

**为什么 exe 有 68 MB？**
桌面版打成了自包含单文件，把 .NET 8 运行时一起塞进了 exe，换来「拷到任何一台 Windows 10/11 上双击就能跑、不用装运行时」。源码编译出的框架依赖版只有几百 KB，但要求机器上装了 .NET 8 桌面运行时。

**同时开第二个会怎样？**
程序有单实例保护，第二次启动会提示「已经在运行」，不会争抢端口。

**怎么彻底恢复？**
点「恢复默认」：停代理、清系统代理、清理 hosts 残留、移除 git 镜像配置。卸载直接删 exe 即可（运行期文件在 `%LOCALAPPDATA%\GitHubAccelerator`）。

**git push 还是慢/失败？**
勾选「git 走镜像克隆/拉取」后重开一个终端。浏览器走代理通道，git 走镜像通道，两条路分开配置。

**怎么彻底卸载？**
1. 在设置页点「恢复默认」（停代理、还原系统代理、清 hosts 残留、移除 git 镜像与开机自启）；
2. 删掉 exe 即可，运行期文件都在 `%LOCALAPPDATA%\GitHubAccelerator`，可整个目录删除；
3. 本机根证书仍在「受信任的根证书颁发机构」里，需要手动清掉（管理员命令行执行）：

```cmd
certutil -delstore Root "GitHubAccelerator Local CA"
```

## 已知限制

- 只覆盖 x64 Windows 10/11，ARM64 与 Win7/8 不提供构建；
- 只接管 GitHub 系域名（`github.com`、`api.github.com`、`codeload.github.com`、`*.githubusercontent.com`、`github.githubassets.com`），其他站点不受影响也不被加速；
- git 走镜像通道（`gh-proxy.com`）只能覆盖 `clone / fetch / pull / push`，GitHub 网页仍需代理通道；
- 企业代理、强制 DNS、深度包检测的网络环境下可能仍不可用，属网络侧限制；
- 命令行工具用 Schannel 后端（如 curl）访问自建根证书签发的站点会报吊销检查失败，浏览器不受影响。

## 目录结构

命名规范：自研项目一律 `Adb.` 前缀——解决方案 `Adb.<产品名>.sln`、项目 `Adb.<产品名>`（不加 `.Wpf`/`.Api` 这类技术后缀，测试项目用 `Adb.<产品名>.Tests`）、命名空间 `Adb.<产品名>` + 文件夹；对外 exe 名与运行期目录保持产品名不变，改名不影响已有安装。

```
GitHub加速器/
├─ Adb.GitHubAccelerator.sln                  # 解决方案：app + tests 两个项目
├─ global.json                       # 锁定 SDK 8.0.x（rollForward latestFeature）
├─ Directory.Build.props             # 版本单一真源 AppVersion + 公共元数据
├─ app/Adb.GitHubAccelerator/        # 桌面端源码（当前主线）
│  ├─ App.xaml / App.xaml.cs         # 启动参数：-auto / -serve / -update / -selftest / -shot / -theme、单实例保护
│  ├─ Theme.cs                       # 明暗主题：换资源字典 + 记住选择（默认明色）
│  ├─ Themes/Light.xaml              # 明色配色（白底卡片 + 深蓝字 + 淡青雾 + 淡网格）
│  ├─ Themes/Dark.xaml               # 暗色配色（深空底 + 浅字 + 青蓝氛围）
│  ├─ MainWindow.xaml / .xaml.cs     # 界面：无边框窗口、能量球 + 盘心按钮、动态星空、球底水面、设置页
│  ├─ Shared/Core.cs                 # 核心：本地代理 + 测速 + 证书 + 系统代理快照/还原
│  ├─ app.manifest                   # asInvoker（双击即用）+ PerMonitorV2 DPI
│  ├─ Assets/app.ico                 # 应用图标（GitHub Octocat，16→256 七个尺寸）
│  ├─ Assets/github-mark.png         # 顶栏标识·明色版（白底黑猫）
│  ├─ Assets/github-mark-dark.png    # 顶栏标识·暗色版（深底白猫）
│  ├─ Assets/bg-deepspace.jpg        # 暗色主题整窗底图（深空青蓝星云 + 透视网格，1536×1024）
│  ├─ Assets/bg-light.jpg            # 明色主题整窗底图（浅冷白薄雾 + 淡网格，1536×1024）
│  ├─ Assets/spark.png               # 粒子光点贴图（透明底）
│  ├─ Assets/water-light.jpg         # 球底水面纹理·明色·靛蓝版（384×384 无缝）
│  ├─ Assets/water-light-teal.jpg    # 球底水面纹理·明色·薄荷青版
│  ├─ Assets/water-dark.jpg          # 球底水面纹理·暗色·靛蓝版
│  ├─ Assets/water-dark-teal.jpg     # 球底水面纹理·暗色·薄荷青版
│  └─ Adb.GitHubAccelerator.csproj   # net8.0-windows / 单文件自包含 / win-x64 / 版本常量注入
├─ tests/Adb.GitHubAccelerator.Tests/    # xUnit 单测：PAC、域名判定、IP 池、版本单一真源
├─ docs/
│  ├─ 架构说明.md                     # 分层、运行链路、PAC 边界、数据目录、命令行参数
│  ├─ 发版流程.md                     # 版本真源、编译/测试、一条命令发版、CI 说明、自检清单
│  └─ 故障排查.md                     # 打不开、退出后断网、证书报错、git 慢
├─ assets/
│  ├─ app.ico                        # 应用图标（与 app/Assets 下同一份）
│  ├─ screenshot.png                 # 界面截图（明色·未启动）
│  ├─ screenshot-run.png             # 界面截图（明色·加速中）
│  ├─ screenshot-dark.png            # 界面截图（暗色·未启动）
│  ├─ screenshot-dark-run.png        # 界面截图（暗色·加速中）
│  ├─ screenshot-menu.png            # 更多操作菜单
│  └─ screenshot-settings.png        # 设置页
├─ build/
│  ├─ build.ps1                      # dotnet publish 出单文件 exe
│  ├─ gen-icon.ps1                   # 从 icon-source 的官方 mark 生成多尺寸 ico 与两版顶栏图
│  ├─ icon-source/GitHub-Mark.png    # 图标源文件（官方 GitHub mark）
│  ├─ check-clean.ps1                # 编译前的仓库洁净闸门（旧名残留/空壳目录/历史形态）
│  ├─ smoke.ps1                      # 端到端冒烟测试（起代理→PAC→真访问→还原代理）
│  └─ release.ps1                    # 一条命令发版（改版本→编译→单测+冒烟→commit→tag→双推→建发行版）
├─ .github/
│  ├─ workflows/build.yml            # push / PR 编译 + 单测 + 版本真源校验
│  ├─ workflows/release.yml          # tag 触发 Actions 自动出 Release
│  ├─ ISSUE_TEMPLATE/bug.yml         # 问题反馈表单（版本/系统/浏览器/日志）
│  └─ PULL_REQUEST_TEMPLATE.md       # PR 模板（验证方式 + 影响面）
├─ SECURITY.md                       # 会改系统哪里、不做什么、漏洞怎么报
├─ dist/                             # 编译产物
├─ 一键加速.bat                        # 双击直接启动 exe（GBK 编码，cmd 下中文不乱码）
├─ CHANGELOG.md                      # 版本演进记录
├─ .gitattributes / .editorconfig     # 行尾、编码与缩进约定
├─ README.md
└─ LICENSE
```

## 自己编译

`global.json` 锁定 8.0.x，`dotnet --version` 应显示 8.0.4xx（本机装了别的 SDK 也会被它切过来）：

```powershell
dotnet build Adb.GitHubAccelerator.sln -c Release
dotnet test tests\Adb.GitHubAccelerator.Tests -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\build.ps1
```

前两条是编译与单测，第三条出单文件 exe：`dist\GitHub加速器.exe`（自包含，约 68 MB）。

> 升版本只改 `Directory.Build.props` 的 `<AppVersion>` 一行，`Core.cs` 与 csproj 里不再有版本字面量（单测与 CI 都会拦住回退）。


发版（自动改版本号、编译、提交、打 tag、双端推送并建好两边发行版）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\release.ps1 -Version 2.3.1 -Notes "修 xxxx"
```

改完代码建议先跑一遍冒烟测试（起代理、校验 PAC、经代理真访问 `github.com`、退出后校验系统代理已还原，失败返回码非 0）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\smoke.ps1
```

> 仓库内的 `.ps1` 均带 UTF-8 BOM，`.bat` 为 GBK，否则 Windows PowerShell 5.1 / cmd 下中文会乱码；`.gitattributes` 已固定这些行尾与编码约定。

## 自动发行与自动升级

- **自动发行**：推 `v*` tag 即触发 GitHub Actions（`windows-latest` + `setup-dotnet` + `dotnet publish`），产出 `GitHubAccelerator.exe` 与 `GitHubAccelerator_<tag>.zip` 并自动建 Release；本地 `release.ps1` 还会同步创建 Gitee 发行版并上传 exe。
- **自动升级**：程序内「检查更新」读取最新 Release 的 `tag_name` 与当前版本比对，发现新版本给出下载入口；开机自启（`-auto`）时同样可用。

## 技术栈

- .NET 8 + `net8.0-windows`，无第三方依赖，界面全部手写自绘；
- 明暗两套主题各是一个 `ResourceDictionary`，界面上所有颜色都走 `DynamicResource`，切主题只是换字典，不用重建窗口；切换时会记住选择；
- 无边框窗口是透明的分层窗口，自己画 12 px 圆角和四周投影，关闭 Win11 系统圆角与系统边框（`WM_NCCALCSIZE` 返回 0 + `DWMWA_WINDOW_CORNER_PREFERENCE=DONOTROUND`），四周留 18 px 透明边距让阴影完整淡出；八向边缘各有一条命中区负责缩放，最大化按显示器工作区限制（不压任务栏），标题栏拖拽、双击最大化、三个窗口按钮全部自绘；
- 证书、代理、测速等核心逻辑与界面解耦，放在 `Shared/Core.cs`，命令行参数 `-serve` 可无界面常驻。

## 说明

- 只做本机流量转发，不上传任何数据、不收集信息、不内置任何第三方加速节点；
- 证书仅覆盖 GitHub 相关域名，私钥保存在 `%LOCALAPPDATA%\GitHubAccelerator\proxy.pfx`，只在本机使用；
- 部分网络环境（企业代理、强制 DNS、防火墙策略）下可能仍受限，属网络侧限制，工具无法绕过；
- 仅供个人学习与提升访问效率使用，请遵守当地法律法规与网络服务条款。

## 反馈与参与

- Bug / 需求：走 [GitHub Issues](https://github.com/lixiaoliyubo/github-accelerator/issues) 或 [Gitee Issues](https://gitee.com/lixiaoliyubo/github-accelerator/issues)，有专门的反馈表单（要填版本、系统、浏览器、日志）；打不开类问题先看 [docs/故障排查.md](docs/故障排查.md)；
- 提 PR：先 `dotnet build Adb.GitHubAccelerator.sln -c Release` 与 `dotnet test` 过一遍，push 后 `build.yml` 会自动编译 + 跑单测 + 校验版本真源；
- 安全漏洞不要用公开 Issue 报，按 [SECURITY.md](SECURITY.md) 私下沟通；
- 版本变化看 [CHANGELOG.md](CHANGELOG.md)，架构、发版细节看 [docs/](docs/)。

## License

MIT
