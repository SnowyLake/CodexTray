# CodexTray

## 目录

- [概览](#概览)
- [效果展示](#效果展示)
- [核心功能](#核心功能)
- [安装与运行](#安装与运行)
- [快速使用](#快速使用)
- [Token Cost 与费用说明](#token-cost-与费用说明)
- [API 监控](#api-监控)
- [监控器插件](#监控器插件)
- [数据与隐私](#数据与隐私)
- [常见问题](#常见问题)
- [许可证](#许可证)

## 概览

`CodexTray` 是一款面向 Windows x64 的系统托盘应用, 用于在一个轻量面板中查看 Codex, Grok, Gemini 与 OpenCode 的订阅额度, 重置时间, token 用量与估算费用, 同时支持监控多个主流 API 账户的余额或费用.

配合 LiteMonitor 或 TrafficMonitor 插件, 还可以将 Codex Weekly, Grok Weekly, Gemini 5 小时额度与 OpenCode 5 小时额度直接展示在系统监控栏中.

本文面向最终用户, 介绍安装, 配置与日常使用. 开发与维护规范见 [AGENTS.md](AGENTS.md).

## 效果展示

![CodexTray showcase](Docs/showcase.png)

## 核心功能

- **多平台订阅额度**: 在独立页面查看 Codex (Session / Weekly / Resets), Grok (Weekly 与产品使用占比), Gemini (Gemini 5 小时/周额度与 Claude & GPT 5 小时/周额度) 及 OpenCode (Session / Weekly / Monthly) 的剩余百分比, 重置时间与可用订阅档位.
- **Token Cost 与趋势分析**: 按滚动周期与自然周期统计 token 总量, 估算费用, 缓存命中率, 模型占比, 30 天或自然月趋势图, 并支持查看本地 Session Logs 明细与平均输出速度.
- **多厂商 API 余额与支出监控**: 在 APIs 页自由添加, 命名, 排序或删除 OpenAI, DeepSeek, OpenRouter, Vercel AI Gateway 与 NewAPI 监控卡片.
- **独立刷新与故障隔离**: 各来源以及各页面的额度与 Token Cost 独立采集并立即更新, 互不阻塞. 失败项显示 `N/A`, 不沿用过期旧值.
- **监控器插件集成**: 自动检测 LiteMonitor 与 TrafficMonitor 目录, 一键部署或同步插件配置.
- **托盘常驻与个性化**: 支持浅色/深色/跟随系统主题, Windows 11 Mica 背景, 开机自启, 隐藏不使用的页面, 面板图钉固定与应用内自动检查更新.

## 安装与运行

1. 前往 [GitHub Releases](https://github.com/SnowyLake/CodexTray/releases) 下载 `CodexTray-vX.Y.Z-win-x64.zip`.
2. 完整解压到普通可写目录, 不要只复制 `CodexTray.exe`. 发布包中的 `Resources` (图标与模型价格表) 和 `Plugins` (监控器插件) 必须保持同目录完整.
3. 确认系统已安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
4. 运行 `CodexTray.exe`.

首次启动会生成默认配置并打开主面板, 之后常驻系统托盘. 重复运行 `CodexTray.exe` 不会启动多实例, 而是直接唤出已有主面板.

## 快速使用

### 托盘与面板操作

- **左键单击托盘图标**: 显示或隐藏主面板.
- **右键单击托盘图标**: 打开菜单, 提供 `Open Panel`, `Refresh Now` 与 `Exit`.
- **悬停托盘图标**: 查看当前可见来源的 Codex Weekly, Grok Weekly, Gemini 5 小时额度与 OpenCode 5 小时额度.
- **切换页面**: 底栏右侧依次排列已启用的页面和设置齿轮. 点击图标即可切换, 图标下方的绿色短线标出当前页.
- **固定与收起**: 点击左下角图钉可固定面板, 图钉变为实心. 再次点击恢复失焦自动收起. 固定状态保持至退出, 期间仍可按 `Esc` 或左键点击托盘图标收起面板.

### 页面说明

使用 Codex, Grok, Gemini 或 OpenCode 页面前, 可先在本机登录对应客户端, CodexTray 会自动复用已有登录信息:

- **Codex**: 需本机已登录 Codex. 展示计划档位, Session / Weekly 额度与 Resets 信息. 额度卡片可通过左下角页点或鼠标滚轮翻页 (Session 仅在有效时显示). 标题栏刷新按钮左侧可切换至 Session Logs.
- **Grok**: 需本机已登录 Grok Build. 展示订阅名称 (旧档名统一对应为 The X Subscription 名称), Weekly 剩余额度, 重置时间与各产品使用占比 (悬停进度条可查看全部产品). 下方 Token Cost 同时汇总本机 Grok Build 与本机已登录的 Cursor 账本中的 Cursor / Grok API 用量; Session Logs 仅列出本机 Grok 记录.
- **Gemini**: 请安装官方 Antigravity CLI (`agy`) 1.4.10 或更高版本, 并在终端登录订阅账号. 定时和手动刷新都会通过 `agy` 查询实时额度. 上方卡片显示 Gemini 的 `Session` (5 小时), 下方卡片依次显示 Gemini 的 `Weekly` 与 Claude & GPT 的 `Session` 和 `Weekly`. 使用 `agy` 1.5.0 或更高版本时, 标题徽章可显示最近确认的个人订阅档位. 悬停可查看套餐全名和确认时间, 换号后点击 Gemini 页的刷新按钮即可重新确认. 套餐查询失败时, 徽章显示 `UNKNOWN`, 本轮额度仍可查看. 下次刷新取得额度后会自动重试套餐查询. Token Cost 与 Session Logs 单独统计本机 Antigravity (含 T3 Code) 与 Gemini CLI 会话, 未安装或登录 `agy` 时仍可使用.
- **OpenCode**: 自动读取本机 OpenCode 登录状态与本地会话记录. 上方大卡片显示 `Session` (5 小时), 下方小卡片切换 `Weekly` 与 `Monthly`. 当本机未登录或已登录但未订阅 OpenCode Go 时, 订阅档位显示为 `FREE` 且三项额度均显示 `100%`. Token Cost 与 Session Logs 汇总通过 OpenCode 调用的全部模型用量 (各页面本地日志互相隔离, Codex, Grok 与 Gemini 不会读取 OpenCode 本地记录; 若在 OpenCode 中使用同一 Grok 账号的云端 `grok-api`, 该笔调用仍会出现在 Grok 的云端账本汇总中).
- **APIs**: 管理自定义 API 余额/费用监控卡片.
- **Settings**: 配置刷新间隔 (1 到 1440 分钟, 默认 1 分钟), 主题, 重置时间格式 (倒计时或具体时间), 开机自启, 可见页面 (`Visible pages`), 插件路径与更新检查. 隐藏某个页面后, 对应后台采集也会停止. `Advanced` 区域提供 `Copy diagnostics` (复制脱敏排查摘要) 与 `Restore last good settings` (恢复上一份有效配置).
- **About**: 查看应用版本, 项目主页与许可证信息.

各页面标题栏的刷新按钮仅刷新当前来源, API 卡片的重试按钮仅刷新单张卡片. 应用启动时及运行中每 6 小时自动检查 GitHub 新版本, 发现更新时在 Settings 导航图标显示提示点, 需手动点击确认后才会下载安装.

## Token Cost 与费用说明

Codex, Grok, Gemini 与 OpenCode 页面均提供按时段汇总的 token 用量, 估算费用, 缓存命中率, 模型占比圆环与趋势图 (支持最近 30 天与当前自然月切换):

- **滚动周期**: `24H` (过去 24 小时), `7D`, `30D`, `Lifetime` (全部历史).
- **自然周期**: `Today`, `Week` (本地周一起), `Month` (本地当月 1 日起), `Year` (本地当年 1 月 1 日起).
- **输出速度 (`Speed`)**: 悬停模型占比圆环或查看 Session Logs 时显示. Grok 基于会话记录的 API 耗时计算 (`N.N tok/s`); Codex, Gemini 与 OpenCode 基于本机响应耗时估算 (`~N.N tok/s`), 仅统计达到输出与耗时门槛的有效样本.
- **部分费用标记 (`*`)**: 当某时段内存在无法估价的模型或字段时, 已知金额后附带 `*` 提示; 模型圆环中云端来源模型名后的 `*` 表示云端记录.

各页面的统计来源与费用口径如下:

| 页面 | 数据来源 | 费用口径 |
| --- | --- | --- |
| Codex | 本机 Codex 会话日志 (含压缩后的 `.jsonl.zst`) | 按本地 `Resources/model-pricing.json` 估算 API 等价成本 (结合服务档位与长上下文阶梯), 不代表订阅实付 |
| Grok | 本机 Grok Build 会话 + 本机已登录 Cursor 账本中的 Cursor / Grok API 用量 | 本机记录优先使用会话自报费用, 缺失或不完整时按本地价格表回算; 云端部分按本地价格表估算并相加 |
| Gemini | 本机 Antigravity (含 T3 Code) 与 Gemini CLI 会话日志 | 只统计能确认模型的用量, 包括有模型记录的 Antigravity 系统检查点. 有本地定价时估算 API 等价成本 |
| OpenCode | 本机 OpenCode 本地数据库与历史会话中的全部调用模型 | 优先按本地价格表估算. 未收录模型可采用自报的正数费用, 官方网关明确报零的免费型号计为 $0 |

OpenCode 按单次请求的输入量匹配长上下文阶梯. 只有整条消息合计的旧记录按基础价估算. Claude 缓存写入按 5 分钟费率估算, 其他未配置写入价的模型按普通输入价估算.

本地价格表采用当前生效的官方公开 API 标准与档位费率估算 (支持 Codex 服务档位与长上下文阶梯, 对 GPT-6.2 Ultrafast 等官方分阶段费率采用当前有效 API 费率), 不包含 Batch/Flex 折扣, 账号优惠券, 缓存存储或独立工具费用, 历史用量会按当前价格表重算, 不可用于核对历史账单.

## API 监控

在 APIs 页点击右上角添加按钮, 选择服务商并填写配置后保存. 在卡片设置页可通过上下箭头调整顺序 (顺序立即生效). 编辑, 保存或删除单张卡片时, 其他卡片未保存的草稿不会丢失.

远程 Base URL 必须使用 `https://`; 本机代理允许使用 `http://` (仅限 `localhost` 或回环地址). 更换服务商或修改目标地址的协议, 主机或端口时, 已填密钥与 User ID 会自动清空以防误发.

| 服务商 | 默认 Base URL | 所需凭据 | 展示指标 |
| --- | --- | --- | --- |
| OpenAI | `https://api.openai.com` | 组织 Admin key (普通项目 key 不可用) | `Used(month)` 显示组织从 UTC 自然月月初至今的累计支出 (USD). 点击 `View balance` 在默认浏览器打开 OpenAI 官方账单页, 选择对应组织即可查看余额 |
| DeepSeek | `https://api.deepseek.com` | API key | 账户 CNY 余额 |
| OpenRouter | `https://openrouter.ai` | Management Key (普通 API key 不适用) | 剩余与已用 credits |
| Vercel | `https://ai-gateway.vercel.sh` | AI Gateway API key (普通账号 token 不适用) | 团队剩余 credits 与累计已用量 |
| NewAPI | 用户实例地址 | Access token + User ID | 剩余与已用额度 |

## 监控器插件

CodexTray 支持 **LiteMonitor** 与 **TrafficMonitor**:

1. 在 Settings 页对应监控器一栏点击 `Auto detect` 自动定位, 或点击 `Browse` 选择包含监控器主程序的目录.
2. 若更新已有 **TrafficMonitor** 插件, 请先退出 TrafficMonitor 以解除 DLL 占用.
3. 点击 `Setup` 部署插件与端口配置.
4. 启动或重启对应监控器, 并在监控器的显示设置中勾选需要的监控项 (例如新增的 `OpenCode`).

插件固定展示四项数据: `Codex` (Codex Weekly), `Grok` (Grok Weekly), `Gemini` (Gemini 5 小时额度) 与 `OpenCode` (OpenCode 5 小时 Session 额度). 隐藏对应页面后该项显示 `N/A`; 全部页面关闭时停止本地插件服务.

升级 CodexTray 或修改 HTTP 端口后, 请按上述步骤重新点击 `Setup` 同步插件文件与端口配置.

## 数据与隐私

- **复用已有登录**: Codex, Grok 与 OpenCode 使用本机已有客户端登录查询各自的官方接口. Gemini 的额度与个人套餐名均由官方 `agy` 返回, 登录与续期也由它管理. 套餐名和确认时间仅保存在内存中. Cursor 与 OpenCode 本地数据库均以只读方式读取, 不自动续期或回写.
- **本地配置文件**: 应用设置保存在 `CodexTray.exe` 同级目录的 `settings.json`, 上一份有效备份保存在 `settings.last-good.json`. API 密钥与 NewAPI User ID 以明文保存 (编辑时的眼睛图标仅用于屏幕遮挡, 非加密存储), 请勿分享设置或备份文件.
- **本地缓存**: Cursor 与 Grok API 云端历史用量缓存在同级目录的 `cursor-usage-cache.json.gz`, Codex 本地解析结果缓存在同级目录的 `codex-usage-cache.json.gz`, 均不包含凭据或聊天内容. 删除这些文件不会影响登录与设置, 下次启动会重新拉取或重建.
- **仅限本机访问**: 插件 HTTP 服务仅监听 `127.0.0.1` (默认端口 `17890`), 不对局域网开放, 且仅输出插件所需的精简显示值.
- **脱敏诊断**: `Copy diagnostics` 仅输出应用版本, 固定来源名称, 最后成功时间与错误分类, 不包含 URL, 账号, 卡片名称或任何凭据.

## 常见问题

### 为什么额度或订阅显示 `N/A` 或 `UNKNOWN`?

请确认当前 Windows 用户已登录对应客户端 (Codex / Grok Build / Antigravity CLI / OpenCode), 且网络可正常访问官方服务. Gemini 用户可在终端运行 `agy --version` 检查版本, 按托盘提示升级或重新登录. 使用 Gemini API key 时, 请在 `agy` 中切换到订阅账号以查看套餐额度. 完成后点击托盘的 `Refresh Now` 重新查询.

### 为什么 Token Cost 显示 `N/A`?

请确认已完整解压发布包 (保留 `Resources/model-pricing.json`), 且本机存在对应客户端的会话日志.

### 为什么 API 卡片报错或显示 `N/A`?

将鼠标悬停在卡片名称或状态圆点上查看错误原因, 也可在 Settings -> Advanced 点击 `Copy diagnostics` 获取排查分类. 请重点核对是否使用了正确类型的密钥 (例如 OpenAI 需组织 Admin key, OpenRouter 需 Management Key, Vercel 需 AI Gateway API key).

### 为什么 LiteMonitor / TrafficMonitor 没有数据或未更新?

请确认 CodexTray 正在运行且 Codex, Grok, Gemini, OpenCode 或 APIs 至少开启一项. 升级应用或修改 HTTP 端口后, 须在 Settings 页重新执行 `Setup`. 若 TrafficMonitor 提示缺少 DLL, 请确认发布包中的 `Plugins/TrafficMonitor/CodexTray.dll` 完整存在.

### 为什么应用内更新失败?

请确认能正常访问 GitHub, 且安装目录普通可写 (不支持符号链接/目录联接目录). 若是从源码自行编译运行 (同目录存在 `CodexTray.dll`), 应用内更新会自动禁用, 请改用正式发布包目录运行.

### 为什么系统托盘看不到图标?

Windows 默认可能将新应用收纳进任务栏右侧折叠区, 请在系统托盘展开区或 Windows 任务栏设置中将 CodexTray 设为始终显示.

## 许可证

本项目基于 [MIT License](LICENSE) 开源.
