# 在线应用商店部署与验收

## 数据流

RelaxKonBuild 与本机工作台均在专用工作区的 output/AppDelivery 和 output/ModuleDelivery 发布。网站 API 只读挂载这两个目录，每次请求读取已生效的索引，无需重启、复制安装包或修改官网系统下载清单。未配置 ExtensionStore:Root 时不注册商店路由。两台机器之间需要可靠的共享卷或独立同步机制，确保先传不可变文件再切换目录。

| HTTPS 路径 | 读取方 | 服务行为 |
|---|---|---|
| /apps/catalog.json | 桌面应用安装器 | 校验已有官方目录结构、ID、版本和大小限制 |
| /apps/{id}/{version}.roapp | 桌面应用安装器 | 仅返回目录中存在且大小及摘要相符的包 |
| /stable/catalog.json | RelaxKonOS 服务端 | 按独立可信策略验证签名、来源和有效期，原样发送签名信封 |
| /{name}.rkmodule | 服务端模块管理 | 仅允许签名目录内未撤销的包，验证 URL、长度和 SHA-256 |

目录要求重新验证。文件支持 GET、HEAD 和 Range。完整性失败返回 503，未上架或已撤销的归档返回 404。桌面目录依赖预配置的可信 HTTPS 源，模块还有签名与设备端序列、撤销历史保护。每次下载会重新计算文件摘要，部署时应考虑磁盘吞吐。

## 一次性配置

1. 先按 [构建端说明](../RelaxKonBuild/README.md) 准备可信独立检出、工作目录和签名配置。ArtifactOrigin 必须是商店专用 HTTPS 根地址，包含结尾斜杠。确定正式来源后保持域名、签名身份与序列历史稳定。测试源和正式源分开。
2. 在构建机运行下面的命令。store-config 读取配置中的本机私钥以导出公钥，不会把私钥写入交付物。只导出官方源，输出目录必须为空。导出只需在初次部署或变更身份时执行。

```powershell
# 从 RelaxKonOS 仓库根目录运行，使用独立的受信任源
dotnet build ../RelaxKonPlatform/Backend/RelaxKonBuild -m:1 -c Release
$cli = '../RelaxKonPlatform/Backend/RelaxKonBuild/bin/Release/net10.0/RelaxKonBuild.dll'
$env:RELAXKON_MODULE_CONFIG = 'E:\ReleaseKeys\store.json'
$work = 'E:\RelaxKonBuild\dev'
dotnet $cli . $work store-config
```

3. 将工作区 output 以只读方式映射到网站 API 主机，例如 /srv/relaxkon/extensions。通过独立可信渠道交付 store-config/module-policy.json 到网站主机的私有配置目录。设置网站 API 环境变量如下。只提供桌面应用时可省略 ModulePolicy，模块路由将保持关闭。

```text
ExtensionStore__Root=/srv/relaxkon/extensions
ExtensionStore__ModulePolicy=/etc/relaxkon/module-policy.json
```

4. 启动 RelaxKonServer，在独立 HTTPS 虚拟主机中包含 [Nginx 路由示例](nginx/extension-store.locations.example)，核对后端端口并运行 nginx -t。使用此 API 路由替换同域旧的直接静态文件路由，避免绕过撤销检查。不要公开 5112、私有工作区、配置片段、签名密钥或日志。
5. 桌面端使用导出的 store-config/catalog-source.json，放入可信客户端分发的 OfficialApps 目录，也可以在系统发布时指定 -OfficialDesktopCatalogUri。模块端审核 store-config/appsettings.host.fragment.json 中的来源 ID、授权模块、公钥指纹、策略修订号和地址，合并到服务内容根的 appsettings.host.json，保留原设置并重启服务。不要从公开下载站自动导入信任。已有自定义策略应使用更高的修订号，并按原有信任历史处理密钥轮换。刷新开关对所有已启用的远程来源生效。
6. 为工作区创建发布计划，执行 sync 或 watch。watch 只观察本地 HEAD 和计划，不自行更新 Git。应用提升 manifest.json 版本，模块提升计划中的版本。相同版本不会重复编译。同步模式下，计划内模块目录进入剩余有效期的最后 20% 时，会重新校验历史归档并递增序列续签。watch 定期复查，默认最长一小时一次。构建机离线或移除全部模块任务后需自行跟踪有效期。

## 用户操作和回退

打开应用安装器，检查在线及随附的官方应用。下载后检查权限和版本，确认安装或更新。模块管理员在组件中心进入服务端模块商店，查看已通过服务端验证的目录。配置片段默认启动时刷新并每 300 秒检查一次，可手动刷新。安装或更新必须先确认计划，网络刷新不会自动加载模块。

首发前先在测试域检查两个索引、真实下载摘要与设备安装回执。同步失败保留已生效的版本。模块撤销使用更高序列的签名目录，不覆盖已公开归档或降低设备信任序列。已安装设备如需回退，另走现有版本回滚流程。需要暂停时停止 watch，保留只读站点。新源未批准前不要切换现有用户的配置。

## 本机验收

在 RelaxKonOS 根目录运行下列命令，使用干净测试检出和新的工作目录。测试在回环地址启动 HTTPS，临时证书仅由本次测试客户端固定信任。测试会故意破坏最终副本，禁止用于真实发布。

```powershell
dotnet run -c Release --project ../RelaxKonPlatform/Backend/Tests/PublisherPackaging.Tests -- --store-acceptance . ../artifacts/test-store
```

覆盖运行中上架、应用下载、两个模块版本的签名与摘要、目录续签、撤销、归档损坏及未列出文件。另在 OS 仓库运行 WindowPreviews 的 --official-store-only 和 ServerModules 的 --module-package-http-checks 验证消费端。
