## 改了什么

<!-- 一句话说清这个 PR 解决什么问题，不要写“优化代码”这类空话 -->

## 怎么验证的

- [ ] `dotnet build Adb.GitHubAccelerator.sln -c Release` 零警告
- [ ] `dotnet test tests\Adb.GitHubAccelerator.Tests -c Release` 全绿
- [ ] `build\smoke.ps1` 全绿（起代理、PAC、真访问 github.com、退出后系统代理已还原）

补充说明（手工验证的步骤、截图等）：

## 影响面

- [ ] 修改了代理 / 证书 / PAC 逻辑（必须跑冒烟测试）
- [ ] 修改了界面（请附 `-shot` 重拍的截图）
- [ ] 升了版本（已同步改 `Directory.Build.props` 的 `<AppVersion>` 与 `CHANGELOG.md`）
- [ ] 只改文档 / 注释

## 备注

<!-- 已知限制、后续待办、需要 reviewers 特别注意的地方 -->
