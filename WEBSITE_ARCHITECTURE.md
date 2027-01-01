# 官网与发布工具的职责边界

[English](WEBSITE_ARCHITECTURE.en.md) · [日本語](WEBSITE_ARCHITECTURE.ja.md)

RelaxKonOS 和 RelaxKonPlatform 各有一个 Git 仓库和解决方案。两者并排检出。OS 维护宿主、SDK、官方应用和模块。平台引用 OS 的共享项目，打包时只读源码。下表路径相对于平台根目录。

| 目录 | 职责 |
| --- | --- |
| [Frontend/website](Frontend/website/README.md) | 公开站点，负责路由、国际化和 Markdown 渲染 |
| [Backend/RelaxKonServer](Backend/README.md) | 官网与商店 API，从 Content 提供文档、发布说明和下载清单 |
| [Frontend/admin](Frontend/admin/README.md) | 本机工作台，负责投稿、审核、渠道选择和任务进度 |
| [Backend/RelaxKonPublisherServer](Backend/RelaxKonPublisherServer/README.md) | 回环地址上的管理 API，负责鉴权、任务编排和日志 |
| [Backend/RelaxKonBuild](Backend/RelaxKonBuild/README.md) | 构建、校验、签名并发布应用和模块 |

## 公开站点

官网通过类型化客户端请求相对路径 `/api`。修改帮助正文时更新 `Backend/RelaxKonServer/Content/Docs` 下的三种语言，浏览器通过 API 获取正文。下载走受控端点。两个后端均不托管 Angular 或 Razor 页面。

## 本机发布

管理端和官网分别构建到 `dist/admin/browser` 和 `dist/website/browser`。管理端与管理 API 仅供本机使用，不随官网部署。浏览器只能提交服务允许的参数，不能传入任意命令或签名密钥。

后端在独立工作区暂存并校验产物，按渠道执行授权发布。不得直接覆盖官网 Content。凭据、本机配置和源码快照不得进入公开站点，凭据和私有配置不得提交到 Git。

[启动与验证](README.md) · 修改架构说明时同步中文、英文和日文版本。
