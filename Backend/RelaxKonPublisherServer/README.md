# 本机扩展发布 API

复制 appsettings.Local.example.json 为忽略提交的 appsettings.Local.json。PublisherPaths.RelaxKonOSPath 指向可信的独立 Git 检出，PublisherPaths.Workspace 指向源码和官网目录之外的专用工作区。旧版 ContentOutputPath 不再使用。迁移前备份完整历史，已有模块源须将原 ModuleDelivery 连同全部归档和目录放到 Workspace/output/ModuleDelivery，并核对签名身份和序列。不要以空目录重置现有源。

## 本机账号和权限

所有 API 和 SignalR 均需 Authorization Bearer 请求头。没有配置有效账号时拒绝请求。样例中的空 TokenHash 无法登录。使用 PowerShell 7 为每个账号单独执行以下命令，保存第一行到安全位置作为登录令牌，仅将第二行填入对应 PublisherUsers 条目的 TokenHash。账号名称和令牌必须各自唯一。不要把明文令牌写进源码、日志或浏览器存储。

```powershell
$token = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$token
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($token)))
```

| 角色 | 可执行的操作 |
|---|---|
| developer | 仅可查看自己的登记项目、投稿记录和审核结果，提交或修订自己的项目 |
| viewer | 查看渠道、快照、项目、任务和日志 |
| builder | 只读权限、Git 同步并发布 Dev、独立打包、取消自己的任务 |
| reviewer | 只读权限、社区投稿审阅和退回、审核并批准 Stable 发布、取消自己的任务 |
| admin | 全部操作，包括续签、回滚、恢复、取消他人任务和管理普通账号角色 |

管理员由 appsettings.Local.json 指定，工作台可切换其他账号的角色或停用。覆盖保存在 Workspace/publisher-roles.json，按令牌摘要匹配，优先于普通账号初始角色。删除账号或换令牌可撤销旧凭据。请限制配置、Workspace 和 ChannelRoot 的读写权限。权限在每个 HTTP 请求时检查，不中断已启动的任务。

## 4A 本机社区投稿

开发者使用独立的 developer 账号。管理员在 appsettings.Local.json 的 PublisherUsers 中增加独立账号与令牌摘要，在 CommunityProjects 中登记 Author、Kind、Id、Repository。参见 [样例](appsettings.Local.example.json)。Author 必须与开发者账号名完全相同且唯一。包名采用小写命名空间，例如 alice.notes。登记的同类型包 ID 只能属于一个作者，不得使用官方前缀。不要重复使用离职开发者的账号名。工作台只能停用或恢复开发者，不能将其切换为内部账号。

1. 在本机准备由管理员管理的普通 Git 仓库，Repository 填工作树绝对路径，须包含 .git 目录。使用可信 Git 元数据和配置，开发者只提交文件内容，没有服务器文件系统权限。禁止将社区仓库放入官方构建计划。单独演练时只需配置私有 Workspace、账号和 CommunityProjects，AutoSync 保持关闭。
2. App 在 .csproj 同目录放置 manifest.json，其中 id 和 version 与表单相符。模块使用 module-release.json，moduleId、project 和 rids 与投稿匹配，runtime 必须为 module-host。项目路径使用仓库相对路径与正斜杠。使用 git rev-parse HEAD 获取完整提交号。取件仅读取登记仓库 HEAD 历史中的提交，未提交文件不会进入快照。
3. 开发者在“社区投稿”提交资料并授权本地留存。服务端按整棵 Git 树取件，每次最多 512 个文件、8 MiB。暂不支持链接、子模块和 LFS 指针。常见密钥文件或凭据特征会阻断受理。规则仅用于本地演练，不能发现全部敏感信息。
4. 审核员或管理员检查模拟报告、文件清单、变更说明及源码，填写意见后通过、退回或拒绝。文本预览上限 256 KiB。退回可按原包同版本提交新修订，通过和拒绝为本次版本的终态。通过只写审核记录，不生成任务、签名或发布。未启用真实 AI、源码上传、远端拉取、社区构建及公开分发。
5. Workspace/submissions 中每次修订一份记录，含原投稿编号、模拟报告和最终决定。按源码路径、文件模式与内容序列化生成快照，按 SHA-256 去重。读取预览和审核前复核摘要。仅由一个 Publisher 实例使用该目录，限制读写权限，记录与快照一同备份。开发者不接触服务端路径、其他作者记录、构建日志及签名接口。

GET /api/publisher/submissions 返回本账号可见的项目与记录，POST 提交。GET /api/publisher/submissions/{key}/files/{index} 供审核员预览，POST /api/publisher/submissions/{key}/decision 接收 action、comment、snapshot。修订时 previous 必须是同一版本最近一次退回记录的 key。

从 RelaxKonOS 目录使用 PowerShell 7.3 以上运行本地验收，先关闭占用 5112 的实例。脚本生成临时 Git 仓库和测试账号，完成后关闭临时服务。

```powershell
dotnet build ../RelaxKonPlatform/Backend/RelaxKonPublisherServer -c Release
../RelaxKonPlatform/Backend/Tests/SubmissionChecks.ps1 ../RelaxKonPlatform/Backend/RelaxKonPublisherServer/bin/Release/net10.0/RelaxKonPublisherServer.dll ../artifacts/phase4a
```

## 渠道工作区

- ModulePublishing 填 Dev 配置，StablePublishing 填 Stable 配置。两者必须使用不同来源、地址和 P-256 密钥，保持相同发布者及用途。迁移时先确认旧配置对应哪个渠道，避免误用正式密钥。只在受信任机器上构建已审核源码。此模式由同一服务账号管理两套密钥，应用角色限制 API 操作，不提供操作系统级密钥隔离。
- PublisherPaths.ChannelRoot 指向阶段 3.2 的私有渠道根目录，其下为 dev 与 stable。Workspace 单独保存权限、任务记录和原独立打包产物。两者均用绝对路径。不要将 Workspace 指向受管渠道或商店公开目录。
- Plan 指向可信本地计划文件，格式参考 [样例](../RelaxKonBuild/plan.example.json)。Branch 留空读取本地 HEAD。AutoSync 默认关闭，改为 true 并重启后立刻同步，之后每 30 秒检查本地提交。不要同时运行 CLI dev-watch。Dev 回滚时自动暂停，恢复后继续。渠道与路径配置变更后重启服务。
- GET /api/publisher/session、channels、tasks 分别读取身份、双渠道状态和任务摘要。POST /api/publisher/channels 支持 sync、review、approve、renew、rollback 和 resume。GET、POST /api/publisher/accounts 仅管理员可用。审批按单个包版本执行，目录变化后须重新审核。历史各显示最近 200 条，完整记录仍在各渠道 history/events.jsonl 中。
- 最近 100 个任务摘要持久化到 Workspace/publisher-jobs.json，进程意外退出时未结束任务标记为失败。失败写入服务器日志并触发 SignalR jobFailed。工作台每 10 秒刷新提醒，可选浏览器桌面通知。无需连接外部通知服务。
- 回滚只恢复目录，不降级设备。备份历史包和目录，详见[命令行说明](../RelaxKonBuild/README.md)。使用 PowerShell 7.3 以上运行 Tests/PublisherChannelChecks.ps1，依次传入已构建的发布服务 DLL、可信 OS 检出和隔离测试目录。测试需要空闲的本机 5112 端口。

## 原有独立打包

只构建应用时不需要模块密钥。模块配置见 [构建说明](../RelaxKonBuild/README.md)。从平台根目录运行 npm run start:publisher，服务只监听本机 5112。请勿通过反向代理对外开放。

- GET /api/publisher/targets 返回官方应用和可独立发布模块。
- POST /api/publisher/generate 接受一个与 sync 数组元素相同的对象，返回任务 ID。系统整包字段和自定义路径均不接受。
- GET /api/publisher/jobs/{id} 获取状态、日志和相对路径。POST /api/publisher/jobs/{id}/cancel 请求取消。进程内保留最近 50 个任务。

发布目标为本机工作区的两个独立目录。网站下载清单、系统安装包与移动端签名不归此 API 管理。
