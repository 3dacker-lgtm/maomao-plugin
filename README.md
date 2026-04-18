# MaomaoApp (Windows)

基础骨架：
- `MaomaoApp.App`：WPF 桌面客户端
- `MaomaoApp.Api`：本地 Minimal API
- `MaomaoApp.Core`：共享模型与 SQLite 初始化

## 运行方式

1. 启动 API：

```powershell
dotnet run --project .\MaomaoApp.Api
```

2. 启动 WPF：

```powershell
dotnet run --project .\MaomaoApp.App
```

默认 API 地址：`http://localhost:5106`
