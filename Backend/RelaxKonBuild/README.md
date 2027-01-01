# RelaxKonBuild

本机命令行工具，仅处理可信的官方源码。无需启动官网或 Publisher HTTP 服务。工具会执行源码中的构建逻辑，模块任务可读取签名密钥，因此不要用于开发者投稿、未审核分支或公网请求。

## 使用

将 RelaxKonPlatform 和 RelaxKonOS 放在同一父目录。使用 .NET 10 SDK，从 RelaxKonOS 目录执行以下 PowerShell 命令。构建机使用独立且可信的干净检出，为每个检出分配一个私有工作目录。同一目录并发执行时第二个进程会失败。

```powershell
dotnet build ../RelaxKonPlatform/Backend/RelaxKonBuild -c Release -m:1
$cli = '../RelaxKonPlatform/Backend/RelaxKonBuild/bin/Release/net10.0/RelaxKonBuild.dll'
$work = '../artifacts/official-dev'
dotnet $cli . $work list
dotnet $cli . $work app relaxkonos.notepad
dotnet $cli . $work app relaxkonos.browser
```

应用版本取自 manifest.json。新增版本前验证现有目录引用的文件大小和 SHA-256。旧包和新包一起交给 DevCli 生成目录。重复版本报错，需先更新源码清单版本。

模块使用私有 JSON 文件，格式参照 ../RelaxKonPublisherServer/appsettings.Local.example.json 的 ModulePublishing 节。配置文件和 P-256 私钥放在源码、工作目录与静态目录之外。固定同一来源、密钥和工作目录才能延续签名历史。

```powershell
$env:RELAXKON_MODULE_CONFIG = 'E:\ReleaseKeys\dev.json'
dotnet $cli . $work module cloud-webdav 1.0.0 win-x64 linux-x64
```

退出码 0 表示本地命令成功，非零时停止后续交付。每个模块任务显式指定三段版本和声明支持的 RID。不要将这些测试命令直接连接到正式密钥或正式源。

## 按指定版本同步（sync 和 watch）

将 [计划样例](plan.example.json) 复制到专用检出之外，按实际需求选择应用和模块。应用读取 manifest.json 的三段版本，模块在计划中明确版本与 RID。仅应用计划无需签名配置。不要直接把示例版本推送到已有正式源。

```powershell
$plan = '../artifacts/dev-plan.json'
dotnet $cli . $work sync $plan
dotnet $cli . $work watch $plan
```

两种入口任选其一。sync 适合在可信 CI 检出固定提交后调用一次。watch 启动即同步，之后每 30 秒比较本地 HEAD 和计划文件摘要，变化时按顺序执行，失败后下轮重试。退出用 Ctrl+C。工具不拉取远端、不切换分支、不创建后台常驻服务。外部更新源码时应暂停构建，使用可信、独占、干净的 Git 工作树。更新计划文件应先写临时文件再改名。

同步模式按包 ID、版本和模块 RID 去重，验证已收录文件后跳过。源码变化必须提升受影响包的版本。没有自动推算依赖或改版本号。每个任务独立生效，失败时已发布的前序任务仍然保留。单个模块的所有选中平台共同更新一次签名目录。重试使用原计划，禁止通过删除活动目录解决版本冲突。同步模式下，计划内的模块目录在剩余有效期不超过 20% 时自动验包并递增序列续签。watch 会定期复查。停用任务后仍须监控目录到期时间。

## Git 增量构建

在 RelaxKonOS 目录运行。使用上述模块测试配置和一个新的私有工作目录。以下三条命令分别用于预览、执行一次、持续轮询，按需选用。

```powershell
$gitWork = '../artifacts/git-dev'
$plan = '../RelaxKonPlatform/Backend/RelaxKonBuild/plan.example.json'
dotnet $cli . $gitWork git-plan $plan
dotnet $cli . $gitWork git-sync $plan
dotnet $cli . $gitWork git-watch $plan
```

- 第一个参数可用可信本地仓库、HTTPS 或 SSH 仓库地址。默认读取该仓库的 HEAD，末尾可追加固定分支名，例如 `git-watch $plan main`。传入本地路径只读取本地提交，不会更新其 origin。自动化应固定受保护分支，使用构建账号的凭据管理器，禁止接收投稿仓库或未审核分支。
- git-plan 会更新私有 git-source 检出，不写发布基线或商店目录。已有签名目录时需要原签名配置。git-sync 适合由可信 CI 在提交后调用。git-watch 每 30 秒拉取，失败后下轮重试，Ctrl+C 退出。没有安装后台服务或对外监听端口。
- 计划是允许发布的范围，每个包只写一次。首次构建计划内全部目标。此后比较各包上次发布的 Git 文件路径、模式和对象 ID，包括项目目录、传递项目引用、显式链接资源、上层构建配置和 App 使用的 DevCli。普通 Markdown 文档和项目外无关文件不触发。分析针对当前仓库的静态引用，不求值任意 MSBuild 条件或自定义生成器。新增动态引用时应先扩展分析并复测。
- App 从清单取版本，模块从计划取版本。输入变化且版本不高于已发布版本时，日志显示 Auto version 并递增最新补丁号。App 仅在临时源码副本中改版本。未变的模块仅补建新增 RID，临期续签无需编译。移出计划不下架旧包。
- 每个包发布成功后分别替换 git-state.json。失败不会推进该包的基线。为每个仓库和发布分支独占一个工作目录，备份基线与 output，避免和手动发布混用。已有目录缺少基线会按首次构建处理，先预览版本。只向商店提供 output 下的交付目录。

在 PowerShell 7.3 以上运行 `../RelaxKonPlatform/Backend/Tests/GitBuildChecks.ps1 $cli . ../artifacts/git-tests`，可使用临时仓库、临时密钥和独立目录验证选包与发布。

## 本地 Dev 和 Stable 渠道

沿用上文的 `$cli` 和 `$plan`。为渠道创建全新的私有根目录。两个配置文件均使用上文的 ModulePublishing 结构。SourceId、ArtifactOrigin 和 P-256 密钥必须分别独立，建议 KeyId 也分开。PublisherId 与 Purpose 必须一致，因为它们已写入模块清单。测试可用 `https://dev.example/` 和 `https://stable.example/`，命令不会向这些地址上传文件。

在只允许访问 Dev 密钥的构建账号下运行以下命令。dev-watch 启动时先同步一次，随后每 30 秒检查 Git。也可用 dev-sync 执行一次。两者都支持在计划路径后追加分支名。

```powershell
$channels = '../artifacts/local-channels'
$env:RELAXKON_MODULE_CONFIG = 'E:\ReleaseKeys\dev.json'
dotnet $cli . $channels dev-watch $plan
```

Dev 写入 dev/output，Stable 写入 stable/output。旧 app、module、sync 和 git-sync 等命令不能直接写入已初始化的渠道目录。现有单渠道工作区保持原样。渠道操作共用一次同步周期的文件锁，忙时稍后重试。

在审核终端设置相同的 Dev 配置及 Stable 配置，当前 CLI 使用两份配置中的密钥推导公钥并检查信任隔离。将 Stable 密钥、配置及 stable 目录的写权限限于审核账号。Dev 账号仅需读取 stable/expiry.json 以显示提醒。命令行审核记录本机用户名，没有联网账号或双人审批。审核摘要用于约束审核对象，不能代替系统权限。

```powershell
$env:RELAXKON_MODULE_CONFIG = 'E:\ReleaseKeys\dev.json'
$env:RELAXKON_STABLE_CONFIG = 'E:\ReleaseKeys\stable.json'
dotnet $cli . $channels review app relaxkonos.notepad 1.0.4
dotnet $cli . $channels review module cloud-webdav 1.0.0
```

按实际版本分别执行。核对版本、归档 SHA-256、模块提交及平台，完成测试后再使用对应输出最后一行的 64 位摘要。拒绝发布时不执行 approve。相应类型的 Dev 或 Stable 目录变化后旧摘要失效，需重新审核。

```powershell
dotnet $cli . $channels approve app relaxkonos.notepad 1.0.4 '替换为应用审核摘要'
dotnet $cli . $channels approve module cloud-webdav 1.0.0 '替换为模块审核摘要'
```

Stable 不重新编译，只复制该版本已验证的归档。模块按该版本所有未发布平台一起审核，改用 Stable 下载地址并重新签署目录。App 沿用现有 SHA-256 校验，未引入新的 App 签名协议。

### 到期和恢复

```powershell
dotnet $cli . $channels status dev
dotnet $cli . $channels status stable
dotnet $cli . $channels renew stable
dotnet $cli . $channels history stable
dotnet $cli . $channels rollback stable module $snapshot
dotnet $cli . $channels rollback dev app $devAppSnapshot
dotnet $cli . $channels resume dev app
```

- status 验证模块目录签名并显示 UTC 到期时间。剩余有效期不超过 20% 时输出 WARNING，过期显示 EXPIRED，二者退出码均为 2。Dev 同步沿用计划内模块自动续签。dev-watch 定期读取 Stable 到期提示文件，正式判断使用 status stable。renew 只更新签名时间和序号，不加入新版本。提示只在本机输出，不发送通知。
- history 的 snapshot 字段是目录 SHA-256，按同一渠道和类型选择上例变量。每次同步或审批引起目录变化时记录历史，history/events.jsonl 保存时间、操作账号、操作及摘要。快照仅复制目录文件，包复用 output 中的不可变归档。备份整个工作区，保留所有旧归档和签名配置。缺包或校验失败时停止切换。
- rollback 恢复指定渠道的整个 app 或 module 列表，保留另一类目录。模块使用更高序号重新签发并保留撤销记录。已安装设备不会自动降级。Dev 回滚暂停整个渠道的自动发布，按回滚的类型逐个 resume 恢复回滚前目录后继续同步。Stable 可通过历史快照恢复，也可以再次审核新版本。
- 从 RelaxKonOS 目录运行 `../RelaxKonPlatform/Backend/Tests/ChannelChecks.ps1 $cli . ../artifacts/channel-tests`，使用隔离副本和临时密钥进行本地复测。

## 接入在线商店

在独立的受信构建机设置 RELAXKON_MODULE_CONFIG 后运行 `dotnet $cli . $work store-config`。按照 [部署与验收](../deployment/ExtensionStore.md) 将只读目录、独立公钥策略、桌面目录地址及模块信任配置分别部署。初始配置完成后，每次发布直接更新在线索引。用户仍需在 RelaxKonOS 确认安装或更新。

## 交付边界

- output/AppDelivery 中的 catalog.json 和按 ID 分组的 .roapp 对应桌面应用源。
- output/ModuleDelivery 中的 catalog.json 和 .rkmodule 对应模块源。按现有 Nginx 模板，目录位于 /stable/catalog.json，归档位于域名根。公钥通过独立可信渠道配置。
- 网站 API 只读挂载两个交付目录。可将 output 映射到 /srv/relaxkon/extensions，参考 [独立 HTTPS 站点配置](../deployment/nginx/extension-store.locations.example)。应用源使用 /apps/catalog.json，模块源使用 /stable/catalog.json。配置后本地索引切换即对该站点生效，先在测试域执行 nginx -t 和真实下载验证。CLI 不上传远端、不安装到设备。

## 复测

在新的测试工作区依次构建两个应用，检查目录有两项，再重复第一个版本，确认退出非零且目录摘要不变。从 RelaxKonOS 目录运行下面的模块验收，使用测试生成的临时密钥。

```powershell
dotnet run --project ../RelaxKonPlatform/Backend/Tests/PublisherPackaging.Tests -c Release -- --module-acceptance . ../artifacts/module-tests
```
