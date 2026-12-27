# QuotaHUD

轻量级 Windows AI 额度实时监控悬浮窗（C# / .NET 9 WPF 单文件版）。

## 监控范围
- **Google AI（Ultra / Pro / Plus / Free · Antigravity / Gemini）**：通过官方 `agy usage --json` 自动识别订阅档位（Ultra / Pro / Pro Trial / Plus / Free），Ultra 与 Pro 展示 5 小时与周额度（含 3P 池与可选 AI Credits 余额），Plus 与 Free 自动适配周额度与重置倒计时
- **OpenAI Codex**：优先通过本机 `codex.exe app-server` (`account/rateLimits/read`) 实时获取 5 小时与周额度，并监听 `%USERPROFILE%\.codex\sessions\**\rollout-*.jsonl` 实现热备与毫秒级对话刷新
- **DeepSeek Harness**：通过官方开放平台 `GET https://api.deepseek.com/user/balance` 获取总余额、充值余额与赠金余额
- **WorkBuddy 中国版**：支持在设置页配置 `workbuddy.cn` 个人会话 Token / Cookie（经 Windows DPAPI 本地加密保存）或对接本地 `workbuddy2api` 网关查询剩余积分

## 使用说明
1. 运行 `publish\QuotaHUD.exe`。
2. 屏幕右上角会出现紧凑的纵向悬浮小卡片（按行展示：AG / CX 每行并排显示 5H 与 7D 额度，DS / WB 无进度条直接显示余额与积分）：
   - **鼠标悬停**：平滑展开详情面板，展示各平台进度条、精确百分比、重置倒计时、余额与积分明细。
   - **左键拖拽**：自由移动位置，靠近屏幕边缘自动吸附并记忆位置。
   - **双击胶囊 / 点击图钉图标**：钉住（固定展开）或取消钉住面板。
   - **右键胶囊 / 系统托盘图标**：刷新、打开设置、重置位置、开机自启动或退出。

## 数据源首次配置提示
- **Google AI（Ultra / Pro / Plus · Antigravity）**：如本机未安装官方 `agy` CLI，可在 PowerShell 中运行：
  ```powershell
  irm https://antigravity.google/cli/install.ps1 | iex
  ```
  安装后运行一次 `agy` 完成 Google 账号登录，QuotaHUD 会自动识别。
- **OpenAI Codex**：开箱自动读取本机 `codex.exe` 与 `~/.codex/sessions` 日志，无需手工配置。
- **DeepSeek Harness**：在设置窗口填入 `DEEPSEEK_API_KEY`（或配置系统环境变量 `DEEPSEEK_API_KEY`）。
- **WorkBuddy 中国版**：在设置窗口填入 `https://www.workbuddy.cn/profile/plans-usage` 的 `Authorization` Bearer Token 或 Cookie（可选 `X-Account-Uid`），或切换为本地网关模式填写 `http://127.0.0.1:<port>/v1/balance`。

## 本地构建与发布
```powershell
dotnet test -c Release
dotnet publish src\QuotaHUD\QuotaHUD.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
