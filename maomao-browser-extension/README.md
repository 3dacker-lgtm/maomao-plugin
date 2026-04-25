# Maomao 1688 草稿助手

这是与 `MaomaoApp.Api` 配套使用的浏览器扩展。

## 目录结构

- `manifest.json`：扩展入口
- `background.js`：后台通信与任务桥接
- `content.js`：1688 商品页信息采集
- `sidebar.html`
- `sidebar.css`
- `sidebar.js`
- `icons/`

## 主要能力

- 采集 1688 商品标题、价格、属性、图片、详情等信息
- 将采集结果发送到本地 WebUI 草稿箱
- 在侧边栏里执行基础整理和提交操作

## 使用方式

1. 启动本地服务：`http://127.0.0.1:51888`
2. 在浏览器里加载目录 `maomao-browser-extension`
3. 打开 1688 商品页，使用插件侧边栏采集并推送草稿
