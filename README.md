# RelaxKon Publisher

内部本机发布工作台。先启动 `RelaxKonPublisherServer`，再运行 `npm start`；界面仅通过其类型化 API 访问 `http://127.0.0.1:5112`。三个绝对路径仅保存在浏览器 `localStorage`，浏览器存储为空时使用后端的本机配置。

客户端可选择 `win-x64`、`win-arm64`、`linux-x64`、`linux-arm64` 与 `osx-arm64`（Apple Silicon）。不再提供 Intel macOS（`osx-x64`）构建。服务端目标仍仅支持 Windows 与 Linux。macOS 输出为便携 ZIP，包内包含启动与签名说明；对外发布前须在 Apple 发布流程中完成签名和公证。

## 开发环境与依赖维护

使用 Node.js 22.x（≥22.22.3）、24.x（≥24.15.0）或 26+，npm 基线为 11.19.1。依赖已统一为 Angular/CLI 22.2.1、TypeScript 6.0.3、RxJS 7.8.2、Vitest 5.0.3 与 jsdom 30.1.2。

新检出先执行 `npm ci`，再执行 `npm start`；使用项目脚本可以确保监听 4201。升级时先运行 `npm outdated`，修改 `package.json` 后执行 `npm update`，同时提交锁文件。Angular 的 TypeScript 约束为 `>=6.0 <6.1`，不要使用强制安装绕过 peer 冲突。验收命令为 `npm run build` 与 `npm test -- --watch=false`。

完整环境、官网 API 与文档维护流程见[官网开发教程](https://relaxkon.com/docs/zh-CN/latest/getting-started/development)。

## 常用命令

| 命令 | 用途 |
| --- | --- |
| `npm start` | 启动开发服务器，访问 <http://localhost:4201/>；源码变更后自动重载 |
| `npm run build` | 生成生产构建，输出到 `dist/` |
| `npm test -- --watch=false` | 运行 Vitest 单元测试 |
| `ng generate component component-name` | 创建组件 |
| `ng generate --help` | 查看其他代码生成选项 |

Angular CLI 命令详见[官方文档](https://angular.dev/tools/cli)。
