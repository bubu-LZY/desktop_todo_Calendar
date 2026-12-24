# desktop_todo_Calendar

一个基于 .NET 9 的桌面日历 / 待办任务工具，采用与捉羊便签一致的真正桌面层与 6 套纸片主题、仅保留月视图，支持中国节假日，以及面向本机 / 局域网 / 组网 AI 客户端的 MCP Server 和 HTTP API。

> 界面有两套宿主：跨平台宿主 `MicaAgenda.Desktop`（Avalonia，Windows / macOS / Linux，Windows 安装包打的就是它）与 `MicaAgenda.App`（WPF，仅 Windows）。两者共用 `MicaAgenda.Core` 的数据层与服务层。

> 仓库与产品展示名：`desktop_todo_Calendar`。  
> 底层工程名仍保留 `MicaAgenda.App`，便于兼容旧数据和既有构建链路。

## 致谢原作者

本项目基于 [zhangyiye18601-spec/mica-agenda](https://github.com/zhangyiye18601-spec/mica-agenda) 二次创作，感谢原作者 [zhangyiye18601-spec](https://github.com/zhangyiye18601-spec) 提供的优秀基础项目。

在此基础上新增/改进的内容包括：

- MCP Server（Model Context Protocol）集成
- HTTP REST API
- 与捉羊便签一致的 6 套纸片主题（米黄 / 纯白 / 薄荷 / 天蓝 / 樱粉 / 石墨）
- 中国节假日联网刷新与本地缓存
- 真正的桌面层（`SetParent` 到桌面宿主，贴在壁纸之上、普通窗口之下）
- 定时提醒（每日汇总含逾期欠账 + 任务到点提醒 + 跨日前逾期预警）、本地 + WebDAV 自动备份
- 内置 AI 助手（OpenAI 兼容接口，支持 function calling、思考模式开关、温度调节、外部 MCP 工具接入）
- 系统托盘常驻
- 纸片卡片 + 10px 透明边 + 悬停动作区（与捉羊便签一致的界面语言）
- 窄窗口响应式布局
- 月视图今日高亮与“今天”定位
- 支持局域网 / 组网（EasyTier / Tailscale / ZeroTier 等）的多地址 MCP 配置

## 在线演示

交互式网页已部署到 GitHub Pages：

https://bubu-lzy.github.io/desktop_todo_Calendar/

该页面是纯前端交互演示，不连接真实数据。

## 功能特性

### 日历视图

只保留月视图（连续滚动时间轴，支持跨月扩展 + 右侧今日任务面板），不再提供周视图 / 年视图 / 任务视图。

### 任务管理

- 点日期格上的 + 或右侧「今日任务」的 + 添加任务（右侧表单可同时设时间与提前提醒）
- 双击日期格空白处添加任务
- 双击已有任务原地编辑
- 右键菜单：完成 / 取消完成、重要 / 取消重要、删除
- 今日任务面板、本周任务完成情况统计
- 任务支持 `YYYY-MM-DD` 日期、具体时间（HH:mm）、重要标记、完成时间
- 任务可设「提前几天 / 几小时 / 几分钟」的到点提醒（三个下拉互斥），到点推到飞书 / 企业微信
- 日期格子里的任务自动带序号（1. 2. 3.），任务条更紧凑

### 背景与界面

- 6 套与捉羊便签一致的主题：米黄、纯白、薄荷、天蓝、樱粉、石墨
- 纸片不透明度可调（0.35 ~ 1.0）
- 10px 透明边 + 10px 圆角纸片卡片 + 悬停动作区
- **只支持真正的桌面层**：作为桌面宿主（带 `SHELLDLL_DefView` 的 WorkerW / Progman）的子窗口，贴在壁纸之上、普通窗口之下，按 Win+D 跟着桌面一起显示；没有置顶或其他层级，点击不会浮起

### 中国节假日

- 内置本地兜底数据
- 支持联网刷新
- 缓存 TTL 与本地缓存
- 显示休息日、调休补班日

### 系统能力

- 系统托盘
- 开机自启
- 锁定窗口位置
- 导入 / 导出 JSON
- 自动备份：每天到点导出全年任务 JSON 到本地，并自动上传到 WebDAV；可在设置里拉取远端备份列表，一键合并导入或覆盖恢复
- 定时提醒：每日汇总（含逾期欠账）+ 逐条任务的到点提醒 + 跨日前的逾期预警

### AI 助手

- 顶栏 AI 按钮打开桌面 AI 对话面板，走 OpenAI 兼容接口的 function calling，直接增删改查任务、管理周期任务、统计复盘、发送报告与备份
- 内置洞察工具：`get_task_stats`（完成率 / 按日分布）、`daily_briefing`（今日任务 + 逾期欠账 + 明日预览）、`move_overdue_tasks`（一键把逾期未完成挪到今天）
- 可直接让 AI 配置推送：`get_notification_settings` / `update_notification_settings`（设置飞书 / 企微 webhook、每天几点汇总提醒、逾期预警、周报 / 月报）与 `send_push_message`（立即推一条消息）；还可查应用状态与 MCP 地址（`get_app_status`）、配 WebDAV 备份与拉取恢复（`update_backup_settings` / `list_webdav_backups` / `import_webdav_backup`）、换模型/温度/思考（`update_ai_settings`）、锁窗口/开机自启（`update_desktop_settings`）、刷新节假日、清空全部任务（需确认）
- **思考模式默认关闭**：设置里可开启（向模型传递 `reasoning_effort` / `enable_thinking` / `thinking`），并可调整采样温度（0~2，默认 0.7）
- **外部 MCP 工具接入**：在设置里添加其他 MCP 服务（http / stdio），AI 会以 MCP 客户端身份自动发现工具，自行选择工具并填写参数去获取外部数据（搜索、网页、文件、数据库等）；支持直接粘贴标准 `mcpServers` 配置 JSON 一键导入（自动识别 command/args/env 与 url/headers）
- 对话面板：回车发送 / Shift+回车换行、等待期间显示工具进度、可随时「停止」、右上角「＋」新开对话（清空历史）
- 模型调用带自动重试（429 / 5xx / 瞬时网络错误）、重复工具调用保护、超长结果截断、历史消息裁剪

## 下载

### 安装包

从 [Releases](https://github.com/bubu-LZY/desktop_todo_Calendar/releases) 下载最新版本：

| 平台 | 文件 |
|---|---|
| Windows | `desktop_todo_Calendar-Setup-6.0.0.exe` |
| 源码 | `desktop_todo_Calendar-Source-6.0.0.zip` |

Windows 安装包打包的是跨平台宿主 `MicaAgenda.Desktop.exe`（Avalonia），不是仅 Windows 的 WPF 宿主。

发布包为自包含版本，无需额外安装 .NET 运行时。安装包未签名，首次运行 SmartScreen 可能提示"未知发布者"，选择「更多信息 → 仍要运行」即可。

## 从源码构建

环境要求：

- .NET 9 SDK（Windows / macOS / Linux 均可）

```bash
git clone https://github.com/bubu-LZY/desktop_todo_Calendar.git
cd desktop_todo_Calendar

dotnet test MicaAgenda.Tests -c Release
dotnet build MicaAgenda.sln -c Release

# 跨平台宿主：MicaAgenda.Desktop（Avalonia）
dotnet publish MicaAgenda.Desktop -r win-x64 --self-contained true -c Release -o pkg
```

### 构建安装程序

需要 [Inno Setup 6](https://jrsoftware.org/isinfo.php)：

```powershell
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" setup.iss
```

## MCP 集成

`desktop_todo_Calendar` 内置 MCP Server，默认端口 `17804`，监听 `0.0.0.0`（基于 `TcpListener`，无需管理员 `netsh http add urlacl`）：

```text
http://<本机/局域网/组网 IP>:17804/mcp
```

设置面板按「组网 > 局域网 > 其他」自动推荐地址，可多选（EasyTier / Tailscale / ZeroTier / WireGuard / 蒲公英等组网网卡优先），「复制 MCP 配置 JSON」会为每个勾选地址生成一个条目。
传输方式：Streamable HTTP + JSON-RPC 2.0。鉴权使用独立 MCP Token（留空时沿用 HTTP API Token）。

### 可用 MCP 工具

| 工具 | 作用 |
|---|---|
| `query_tasks` | 查询任务 |
| `add_task` | 添加任务 |
| `update_task` | 编辑任务 |
| `delete_task` | 删除任务 |
| `complete_task` | 标记完成 |
| `uncomplete_task` | 取消完成 |
| `batch_tasks` | 批量操作 |

### MCP 客户端配置

Claude Desktop / Cursor 可添加：

```json
{
  "mcpServers": {
    "desktop_todo_Calendar": {
      "type": "http",
      "url": "http://<组网或局域网 IP>:17804/mcp",
      "headers": {
        "Authorization": "Bearer YOUR_TOKEN_HERE"
      }
    }
  }
}
```

应用内“复制 MCP 配置 JSON”会自动带上当前真实 Token，并按勾选地址生成多条目配置。请勿将真实 Token 提交到仓库。

### Skill 文档

完整的 AI 调用说明已放在 [SKILL.md](SKILL.md)。

该文档覆盖：

- MCP 生命周期方法
- 全部业务工具
- 每个工具的参数、返回结构和调用示例
- 鉴权方式
- 错误处理
- Python / JavaScript / curl 示例

## HTTP API

内置 HTTP API，默认端口 `17803`，仅监听 localhost。

```text
http://localhost:17803
```

支持任务查询、新增、编辑、删除、完成/取消完成、批量操作。详见 [API.md](API.md)。

鉴权支持两种方式：

```http
Authorization: Bearer <token>
```

或：

```http
X-Auth-Token: <token>
```

## 数据与隐私

所有任务和配置默认保存在本机用户数据目录中，不上传到服务器。

请勿把以下内容提交到公开仓库：

- 真实 API Token
- 飞书 / 企业微信 webhook 地址
- 本机绝对路径
- 个人账号、密钥、密码

本项目文档中的 Token 一律使用 `YOUR_TOKEN_HERE` 或 `<token>` 占位。

## 项目结构

```text
.
├── MicaAgenda.Core/                 # 共用数据层、主题目录、桌面层 MCP 服务
│   ├── Models/                      # ThemeCatalog / CalendarSettings / WindowBounds / AppConfig
│   ├── Services/                    # McpServer / McpHttpListener / LocalAddressCatalog / McpClientConfig
│   └── ViewModels/
├── MicaAgenda.Desktop/              # Avalonia 跨平台宿主（Windows 安装包打的就是它）
│   ├── Services/DesktopLayer.cs     # 真正的桌面层（SetParent 到桌面宿主）
│   ├── MainWindow.axaml(.cs)
│   └── SettingsWindow.axaml(.cs)
├── MicaAgenda.App/                  # WPF 遗留宿主（仅 Windows，共用 Core）
│   ├── Services/DesktopLayer.cs
│   └── ...
├── MicaAgenda.Tests/
├── docs/
│   └── index.html
├── setup.iss
├── API.md
├── SKILL.md
├── CHANGELOG.md
├── LICENSE
└── MicaAgenda.sln
```

## License

本项目遵循 [GNU General Public License v3.0](LICENSE)。
