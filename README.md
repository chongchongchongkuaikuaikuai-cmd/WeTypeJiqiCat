# WeTypeJiqiCat

将搜狗输入法动态皮肤（`.ssf` APNG 动画包，如《极其猫条·星眠轻摇》）以**零入侵透明磁吸层**的形式移植到 Windows 版**微信输入法（WeType 3.x）**。

## 特性

- **零入侵架构**：不修改、不注入微信输入法任何二进制文件，微信输入法版本自动升级后依然可用。
- **原版 APNG 动画还原**：内置纯 C# APNG 解码器，直接读取 `.ssf` 皮肤包中的 32 帧 12.5 FPS 横排/竖排动态帧与状态栏猫头。
- **像素级实时贴合**：通过 `SetWinEventHook` 与 `UpdateLayeredWindow` 追踪 `WeType.NativeCandidate.Direct2D.v2` 与 `wetype.statusbar.window`，自动居中镂空露出原生文字，支持深色/浅色模式、单行/双行、横排/竖排自适应，全程鼠标穿透、不抢占打字焦点。
- **系统托盘实时微调**：右键托盘图标可开关皮肤、开关状态栏猫头、设置开机自启动；双击托盘图标可实时调节缩放、X/Y 位置偏移、内框透明留白与不透明度。

## 使用方法

1. 前往 [Releases](../../releases) 下载 `WeTypeJiqiCat-v1.0.0-win-x64.zip` 并解压（需安装 [.NET 6.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/6.0)）。
2. 前往原皮肤作者仓库下载搜狗皮肤包：
   - 皮肤来源：[yyyyolo7a79-sketch/jiqi-cat-sogou](https://github.com/yyyyolo7a79-sketch/jiqi-cat-sogou)（《极其猫条·星眠轻摇 1.2.ssf》）
3. 将 `.ssf` 文件放入程序同级的 `skins\` 目录下。
4. 运行 `WeTypeJiqiCat.exe`，切换到微信输入法打字即可生效。

## 从源码构建

```powershell
dotnet publish WeTypeJiqiCat.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o .\publish
```

## 致谢与声明

- 动态皮肤美术素材版权归原皮肤作者 [yyyyolo7a79-sketch/jiqi-cat-sogou](https://github.com/yyyyolo7a79-sketch/jiqi-cat-sogou) 所有，本仓库仅提供开源加载与渲染程序，不包含第三方 `.ssf` 素材文件。
- 本项目基于 MIT 协议开源。
