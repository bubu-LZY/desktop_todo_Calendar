# desktop_todo_Calendar 桌面日历 — 接口说明

程序内置两类接口：**HTTP API**（供任意程序/脚本调用）和 **MCP Server**（供 AI 客户端调用）。此外还提供定时提醒、自动备份、桌面嵌入等能力，均可通过应用内「⚙ 设置」面板配置。

## MCP 接口（供外部 AI 客户端连接）

内置 MCP Server（Model Context Protocol，Streamable HTTP 传输），默认端口 `17804`，监听 `0.0.0.0`（基于 `TcpListener`，无需管理员 `netsh http add urlacl`）。

- **端点**：`http://<本机/局域网/组网 IP>:17804/mcp`（设置面板按「组网 > 局域网 > 其他」自动推荐地址，可多选）
- **鉴权**：独立 MCP Token（`Authorization: Bearer <token>` 或 `X-Auth-Token`），留空时沿用 HTTP API Token
- **适用网络**：本机、局域网、EasyTier / Tailscale / ZeroTier / WireGuard / 蒲公英等组网
- 支持 Claude Desktop / Cursor 等支持 MCP 的客户端直接连接。

### 可用工具（与 HTTP API 能力完全一致）

| 工具 | 说明 | 关键参数 |
|---|---|---|
| `query_tasks` | 查询任务 | `range`(today/week/month/year/all)、`date`(YYYY-MM-DD) |
| `add_task` | 添加任务 | `title`(必填)、`date`、`isImportant` |
| `update_task` | 编辑任务 | `id`(必填)、`title`、`date`、`isImportant` |
| `delete_task` | 删除任务 | `id`(必填) |
| `complete_task` | 标记完成 | `id`(必填) |
| `uncomplete_task` | 取消完成 | `id`(必填) |
| `batch_tasks` | 批量增删改查 | `operations`(数组) |
| `get_task_stats` | 区间统计（完成率、按日分布） | `range`、`start`、`end` |
| `daily_briefing` | 今日简报（今天 / 逾期 / 明天） | `date`(可选) |
| `move_overdue_tasks` | 把逾期未完成任务批量改期 | `to`、`before`、`from` |
| `ai_chat` | 用自然语言让 AI 调工具完成任务 | `message`、`sessionId`、`resetSession` |
| `get_notification_settings` | 查看提醒 / 推送 / 报告设置（webhook 脱敏） | 无 |
| `update_notification_settings` | 修改飞书 / 企微 webhook、每日汇总提醒、逾期预警、定时报告 | 见工具说明 |
| `send_push_message` | 立即推送一条自定义消息到飞书 / 企微 | `message`、`title`、`channel` |
| `get_app_status` | 应用状态：版本 / API / MCP 地址 / 模型 / 开关摘要 | 无 |
| `get_backup_settings` | 查看备份与 WebDAV 设置（密码脱敏） | 无 |
| `update_backup_settings` | 修改备份时间与 WebDAV 配置 | `backupEnabled`、`backupTime`、`webDavUrl`、`webDavUsername`、`webDavPassword`、`webDavDirectory` |
| `list_webdav_backups` | 列出 WebDAV 远端备份 | 无 |
| `import_webdav_backup` | 从 WebDAV 拉取备份导入（合并 / 覆盖） | `name`、`mode`(merge/replace)、`confirm` |
| `get_ai_settings` / `update_ai_settings` | 查看 / 修改 AI 模型、温度、思考模式等 | `baseUrl`、`apiKey`、`model`、`temperature`、`thinkingEnabled`、`autoCompleteUrl` |
| `update_desktop_settings` | 锁定窗口位置 / 开机自启 | `lockWindow`、`autoStart` |
| `refresh_holidays` | 立即刷新节假日数据 | 无 |
| `delete_all_tasks` | 清空全部任务（需显式确认） | `confirm`(必须为 true) |
| `get_app_status` | 应用状态：版本 / API / MCP 地址 / 模型 / 开关摘要 | 无 |
| `get_backup_settings` | 查看备份与 WebDAV 设置（密码脱敏） | 无 |
| `update_backup_settings` | 修改备份时间与 WebDAV 配置 | `backupEnabled`、`backupTime`、`webDavUrl`、`webDavUsername`、`webDavPassword`、`webDavDirectory` |
| `list_webdav_backups` | 列出 WebDAV 远端备份 | 无 |
| `import_webdav_backup` | 从 WebDAV 拉取备份导入（合并 / 覆盖） | `name`、`mode`(merge/replace)、`confirm` |
| `get_ai_settings` / `update_ai_settings` | 查看 / 修改 AI 模型、温度、思考模式等 | `baseUrl`、`apiKey`、`model`、`temperature`、`thinkingEnabled`、`autoCompleteUrl` |
| `update_desktop_settings` | 锁定窗口位置 / 开机自启 | `lockWindow`、`autoStart` |
| `refresh_holidays` | 立即刷新节假日数据 | 无 |
| `delete_all_tasks` | 清空全部任务（需显式确认） | `confirm`(必须为 true) |
| `get_notification_settings` | 查看提醒 / 推送 / 报告设置（webhook 脱敏） | 无 |
| `update_notification_settings` | 修改飞书 / 企微 webhook、每日汇总提醒、逾期预警、定时报告 | 见工具说明 |
| `send_push_message` | 立即推送一条自定义消息到飞书 / 企微 | `message`、`title`、`channel` |

### MCP 配置 JSON（一键复制）

在设置面板勾选一个或多个地址（例如同时勾选 EasyTier 组网 IP 与局域网 IP），点击「复制 MCP 配置 JSON」，得到（已含鉴权 Token，每个地址生成一个条目）：

```json
{
  "mcpServers": {
    "desktop_todo_Calendar": {
      "type": "http",
      "url": "http://<组网或局域网 IP>:17804/mcp",
      "headers": {
        "Authorization": "Bearer <token>"
      }
    },
    "desktop_todo_Calendar_2": {
      "type": "http",
      "url": "http://<另一个 IP>:17804/mcp",
      "headers": {
        "Authorization": "Bearer <token>"
      }
    }
  }
}
```

### Skill 文档（一键复制）

设置面板点击「复制 Skill 文档」，得到描述全部工具能力的 Markdown，可直接交给外部 AI 作为调用说明。

---

## HTTP API

内置 HTTP 服务，默认端口 `17803`，仅监听本机（`localhost` / `127.0.0.1`）。
供其他 Agent 通过 HTTP 调用，管理日历任务。

## 鉴权

每次请求需带 Token（Token 见 `%AppData%\MicaAgenda\api-token.txt`，首次运行自动生成）。

两种方式任选其一：

```
X-Auth-Token: <token>
```
或
```
Authorization: Bearer <token>
```

无 Token 或 Token 错误返回 `401`。

## 接口一览

基础地址：`http://localhost:17803`

### 1. 健康检查
```
GET /api/health
```

### 2. 查询任务清单
```
GET /api/tasks?range=<范围>
GET /api/tasks?date=<YYYY-MM-DD>
```
`range` 取值：`today`（今日，默认）/ `week`（本周）/ `month`（本月）/ `year`（本年）/ `all`（全部）。
`date` 指定某一天（优先级高于 range）。

返回示例：
```json
{ "range": "today", "count": 1, "tasks": [ { "id": "...", "date": "2026-08-25", "title": "开会", "isCompleted": false, "isImportant": true, "createdAt": "...", "completedAt": null } ] }
```

### 3. 添加任务（某一天）
```
POST /api/tasks
Content-Type: application/json
{ "title": "任务内容", "date": "2026-08-25", "isImportant": true }
```
`date` 省略时默认今天，`isImportant` 省略时默认 false。

### 4. 编辑任务
```
PUT /api/tasks/{id}
{ "title": "新标题", "date": "2026-08-26", "isImportant": false }
```
字段均可选，只更新传入的字段。

### 5. 删除任务
```
DELETE /api/tasks/{id}
```

### 6. 标记完成 / 取消完成
```
POST /api/tasks/{id}/complete     # 标记完成
POST /api/tasks/{id}/uncomplete   # 取消完成
```
（POST 无 body，调用方请确保带 `Content-Length: 0`；requests/fetch 等客户端会自动处理。）

### 7. 批量增删改查
```
PUT /api/tasks
{ "operations": [
    { "action": "add", "title": "任务A", "date": "2026-08-25", "isImportant": true },
    { "action": "update", "id": "<id>", "title": "改名" },
    { "action": "delete", "id": "<id>" },
    { "action": "complete", "id": "<id>" },
    { "action": "uncomplete", "id": "<id>" }
] }
```
`action` 取值：`add`/`create`、`update`/`edit`、`delete`/`remove`、`complete`、`uncomplete`/`incomplete`。
返回 `{ "results": [ ...每个操作的结果或错误... ] }`。

## 调用示例（curl）

```bash
TOKEN="<你的token>"
BASE="http://localhost:17803"

# 查今日
curl -H "X-Auth-Token: $TOKEN" "$BASE/api/tasks?range=today"

# 加任务
curl -X POST -H "X-Auth-Token: $TOKEN" -H "Content-Type: application/json" \
  -d '{"title":"写周报","date":"2026-08-25"}' "$BASE/api/tasks"

# 标记完成
curl -X POST -d '' -H "X-Auth-Token: $TOKEN" "$BASE/api/tasks/<id>/complete"
```

## 定时提醒配置

提醒走飞书 / 企业微信机器人 webhook，配置在 `%AppData%\MicaAgenda\app-config.json`：

```json
{
  "ReminderEnabled": true,
  "ReminderTime": "09:00",
  "OverdueWarnEnabled": true,
  "OverdueWarnTime": "21:00",
  "FeishuWebhook": "https://open.feishu.cn/open-apis/bot/v2/hook/xxx",
  "WeComWebhook": "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=xxx"
}
```

`ReminderEnabled` 是总开关，它控制下面**三种**推送：

| 推送 | 触发时机 | 内容 |
|---|---|---|
| 每日汇总 | `ReminderTime` | 当天任务清单：待完成 / 已完成 / **已逾期**（仅列最近 30 天）三段 |
| 到点提醒 | 任务时间 − 任务自选的提醒档位 | 单条任务；一条任务勾了多个档位就各推一次 |
| 逾期预警 | `OverdueWarnTime` | 当天还没做完的任务（跨日前的催办），另附往期逾期总数 |

- `ReminderTime`：每日汇总时间（HH:mm）。
- `OverdueWarnEnabled` / `OverdueWarnTime`：逾期预警的开关与时间（HH:mm），应与汇总时间拉开（例如 09:00 / 21:00）。
- `FeishuWebhook` / `WeComWebhook`：留空则对应渠道不启用，两者可同时填。

**逾期口径**：跨过**任务当日的 24:00** 才算逾期。所以「今天」的任务即便时刻已经过了，也仍算当天待办，
上面的逾期预警就是为跨日之前留的最后一次提醒。

> **推送正文是纯文本**（`msgtype=text`）。任务标题里若带 Markdown 记号（`**粗体**`、`# 标题`、列表 `- `），
> 会先被剥成纯文本再推送 —— 不会把源码样式原样发出去，也不会撑坏清单的编号结构。

> **开机补发**：两个「今天已推」标记都会持久化到本地（`reminder-state.json`）。若电脑在提醒时间前关机，开机自启后程序会自动检查——当天尚未推送且已过时间，则立即补发一次；若还没到点则正常等待。汇总与预警各自独立计一次，早上收过汇总不影响晚上收到预警。

## 自动备份（本地 + WebDAV）

每天到点自动把**全年任务**导出为 JSON，保存到本地，并在配置了 WebDAV 时自动上传到远端目录。相关配置：

```json
{
  "BackupEnabled": true,
  "BackupTime": "23:00",
  "WebDavUrl": "https://dav.example.com/dav/",
  "WebDavUsername": "user",
  "WebDavPassword": "app-password",
  "WebDavDirectory": "MicaAgenda"
}
```

- `BackupTime`：每天备份时间（HH:mm）。
- 本地备份文件保存在 `%AppData%\MicaAgenda\backups\`，文件名形如 `micaagenda-backup-2026-20260825-230000.json`，保留最近 30 份。
- **WebDAV**：兼容坚果云 / Nextcloud / OwnCloud / Alist / 群晖等支持 Basic Auth 的 WebDAV 服务；上传前自动 MKCOL 创建远端目录；备份文件同样以 `micaagenda-backup-*.json` 命名。
- **从 WebDAV 拉取导入**：设置面板「刷新列表」列出远端备份（最新在前），可选择「导入所选（合并）」或「覆盖导入（清空后恢复）」。
- 备份不再推送飞书 / 企业微信（飞书 / 企微 webhook 仅用于提醒与报告）。

> **开机补备份**：备份状态持久化到 `backup-state.json`。电脑关机重启后，若当天尚未备份且已过备份时间，自启时立即补一次备份。

## 导入 / 导出 JSON

在应用设置面板中提供三个按钮：

- **立即备份**：手动触发一次备份（导出到本地；配置了 WebDAV 时同时上传）。
- **导出 JSON**：把全年任务导出为 JSON 文件到任意位置。
- **导入 JSON**：从 JSON 文件导入任务（按任务 Id 去重合并，已存在的跳过）；WebDAV 备份还支持覆盖导入。

导出的 JSON 结构：

```json
{
  "app": "MicaAgenda",
  "version": 1,
  "exportedAt": "2026-08-25T...",
  "year": 2026,
  "tasks": [ { "id": "...", "date": "2026-08-25", "title": "...", "isCompleted": false, "isImportant": true, "createdAt": "...", "completedAt": null } ]
}
```

## 桌面嵌入说明

`app-config.json` 中的行为开关：

- `EmbedDesktop`（默认 true）：嵌入壁纸层，位于桌面图标下方，Win+D 不消失。
- `LockWindow`（默认 true）：锁定位置，禁止拖动/缩放。
- `ApiPort`：API 端口（默认 17803）。
- `ApiToken`：API Token（留空首次运行自动生成）。
- `McpEnabled`（默认 true）：是否开放 MCP 接口。
- `McpPort`：MCP 端口（默认 17804）。

> 以上所有配置均可直接在应用内「⚙ 设置」面板修改，无需手改 JSON 文件。关闭窗口会隐藏到系统托盘（不退出），托盘图标可重新打开、打开设置或退出。
