# RelaxKon Publisher

内部本机发布工作台。先启动 `RelaxKonPublisherServer`，再运行 `npm start`；界面仅通过其类型化 API 访问 `http://127.0.0.1:5112`。三个绝对路径仅保存在浏览器 `localStorage`，浏览器存储为空时使用后端的本机配置。

客户端可选择 `win-x64`、`win-arm64`、`linux-x64`、`linux-arm64` 与 `osx-arm64`（Apple Silicon）。不再提供 Intel macOS（`osx-x64`）构建。服务端目标仍仅支持 Windows 与 Linux。macOS 输出为便携 ZIP，包内包含启动与签名说明；对外发布前须在 Apple 发布流程中完成签名和公证。

## 开发环境与依赖维护

使用 Node.js 22.x（≥22.22.3）、24.x（≥24.15.0）或 26+，npm 基线为 11.19.1。依赖已统一为 Angular/CLI 22.2.1、TypeScript 6.0.3、RxJS 7.8.2、Vitest 5.0.3 与 jsdom 30.1.2。

新检出先执行 `npm ci`，再执行 `npm start`；使用项目脚本可以确保监听 4201。升级时先运行 `npm outdated`，修改 `package.json` 后执行 `npm update`，同时提交锁文件。Angular 的 TypeScript 约束为 `>=6.0 <6.1`，不要使用强制安装绕过 peer 冲突。验收命令为 `npm run build` 与 `npm test -- --watch=false`。

完整环境、官网 API 与文档维护流程见[官网开发教程](https://relaxkon.com/docs/zh-CN/latest/getting-started/development)。

## Development server

To start a local development server, run:

```bash
npm start
```

Once the server is running, open your browser and navigate to `http://localhost:4201/`. The application will automatically reload whenever you modify any of the source files.

## Code scaffolding

Angular CLI includes powerful code scaffolding tools. To generate a new component, run:

```bash
ng generate component component-name
```

For a complete list of available schematics (such as `components`, `directives`, or `pipes`), run:

```bash
ng generate --help
```

## Building

To build the project run:

```bash
ng build
```

This will compile your project and store the build artifacts in the `dist/` directory. By default, the production build optimizes your application for performance and speed.

## Running unit tests

To execute unit tests with the [Vitest](https://vitest.dev/) test runner, use the following command:

```bash
ng test
```

## Running end-to-end tests

For end-to-end (e2e) testing, run:

```bash
ng e2e
```

Angular CLI does not come with an end-to-end testing framework by default. You can choose one that suits your needs.

## Additional Resources

For more information on using the Angular CLI, including detailed command references, visit the [Angular CLI Overview and Command Reference](https://angular.dev/tools/cli) page.
