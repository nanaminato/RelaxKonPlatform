# RelaxKonPlatform

平台开发入口。把 RelaxKonOS 与 RelaxKonPlatform 放在同一父目录。Rider 打开 RelaxKonPlatform.sln，VS Code 打开 RelaxKon.code-workspace 可同时查看两个仓库。无需旧官网、后端和发布者三个检出。平台项目通过项目引用使用独立 OS 仓库中的 Protocol 和 ServerModules.Packaging。

## 在本地开始

使用 .NET 10 SDK、Node.js 24.15 或符合 package.json 的其他版本，推荐使用 npm 11.19.1。以下命令在 RelaxKonPlatform 根目录运行。

| 命令 | 作用 |
|---|---|
| npm ci | 从唯一的锁文件安装两个前端的依赖 |
| npm run build | 构建整个 .NET 解决方案和两个 Angular 应用 |
| npm run verify | 核对语言包、截图、前端测试并运行后端基础检查 |
| npm run start:api | 启动官网 API，HTTPS 7252 和 HTTP 5062 |
| npm start | 启动官网 4200，代理至本机官网 API |
| npm run start:publisher | 启动回环管理 API 5112 |
| npm run start:admin | 启动管理界面 4201 |
| npm run build:website | 生成站点地图并构建官网 |
| npm run build:admin | 仅构建管理端 |

各启动命令独立运行，按需开终端。首次使用 Publisher 前按[本机服务说明](Backend/RelaxKonPublisherServer/README.md)配置账号、工作区和测试密钥。本地私密配置不会随源码迁移。同步和管理操作需单独授权，避免新旧服务共用工作目录。请勿将管理端、私有配置和源码快照放入官网目录。

## 目录

| 路径 | 内容 |
|---|---|
| [Frontend/website](Frontend/website/README.md) | 官网、帮助文档、下载与国际化，产物 dist/website/browser |
| [Frontend/admin](Frontend/admin/README.md) | Publisher 工作台、开发者投稿、审核与渠道管理，产物 dist/admin/browser |
| [Backend/RelaxKonServer](Backend/README.md) | 官网与商店 API、内容和交付服务 |
| [Backend/RelaxKonPublisherServer](Backend/RelaxKonPublisherServer/README.md) | 本机账户、权限、任务及投稿 API |
| [Backend/RelaxKonBuild](Backend/RelaxKonBuild/README.md) | Git 增量检测、打包、验包及签名发布 |
| Backend/Tests | 端到端复测脚本与发布测试项目 |
| [Backend/deployment](Backend/deployment/ExtensionStore.md) | 现有模板与交付工具。正常构建不会执行部署 |

统一构建的后端输出位于 artifacts/dotnet。若按子目录文档单独执行 dotnet build，使用对应项目默认的 bin 目录。系统本体由独立的 RelaxKonOS 管理。

[官网与发布工具的职责边界](WEBSITE_ARCHITECTURE.md)

## 迁移记录

本机导入保留了三个来源的提交历史，import/RelaxKon 对应官网，import/RelaxKonPublisher 对应管理前端，import/RelaxKonServer 对应后端。合并时还纳入原工作树中未提交的功能，包括 4A 本地投稿。原仓库名仅用于追溯迁移历史。平台未设置远程推送地址，后续如计划公开仓库，请先检查合并前的历史和发布文件。

- [整合开发计划](DEVELOPMENT_PLAN.md)
- [构建与商店开发计划](RelaxKonBuild_DEVELOPMENT_PLAN.md)
