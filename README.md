# Maomao Ozon Workspace

当前仓库只保留 3 个核心模块：

- `MaomaoApp.Api`：本地服务端 + WebUI，负责草稿编辑、AI 生成、Ozon 接口调用和本地缓存管理
- `MaomaoApp.Core`：SQLite 存储、仓储层、共享模型
- `maomao-browser-extension`：1688 采集插件，把商品信息送入本地草稿箱

## 启动方式

```powershell
dotnet run --project .\MaomaoApp.Api\MaomaoApp.Api.csproj
```

默认访问地址：

- WebUI：`http://127.0.0.1:51888`

## 浏览器插件

在 Chromium 内核浏览器中加载已解压扩展：

- `.\maomao-browser-extension`

## 目录职责

```text
MaomaoApp.Api/
  Contracts/      Web API 请求结构
  Services/       Ozon、AI、草稿与类目逻辑
  wwwroot/        WebUI 静态资源
  data/           本地类目/属性种子数据

MaomaoApp.Core/
  Models/         共享数据模型
  Storage/        SQLite 数据访问

maomao-browser-extension/
  background.js   后台桥接
  content.js      1688 页面采集
  sidebar.*       插件侧边栏 UI
```

## 当前工作流

1. 在 1688 页面通过插件采集商品
2. 推送到 WebUI 草稿箱
3. 在草稿编辑页执行 AI 生成
4. 手动核对类目、属性、图片和文案
5. 提交到 Ozon
