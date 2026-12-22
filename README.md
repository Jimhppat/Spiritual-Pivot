# Spiritual Pivot

桌面界面设计、开发和评审以 [UI 视觉规范](docs/ui/visual-style.md) 为准。

接入硬件以 [硬件接入约定](docs/design/device-access.md) 为准。

## 日志

侧边栏“日志”显示本次运行最近 1000 条记录。完整日志按天写入 `%LOCALAPPDATA%\Spiritual Pivot\logs`，保留 14 天。

桌面端通过 [AppLog](src/SpiritualPivot.Desktop/Logging/AppLog.cs) 写日志，`ProjectError.Show` 和 `ProjectDialog.ShowErrorAsync` 会自动记录，传入异常对象即可保留堆栈。其他项目不引用 Serilog，使用 `Trace.TraceWarning` 或 `Trace.TraceError` 输出诊断。`Trace.WriteLine` 按最低级别处理，默认不记录。

## 构建与发布

桌面项目的构建产物会按配置输出到项目根目录的 `Program` 文件夹。

```powershell
dotnet build .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Debug
dotnet build .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Release
```

对应目录分别是 `Program\Debug` 和 `Program\Release`。

发布目录使用 `dotnet publish` 生成。框架依赖发布输出到 `Program\Release\publish`。

```powershell
dotnet publish .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj -c Release
```

Windows x64 自包含发布输出到 `Program\Release\win-x64`，目标电脑无需预装 .NET 运行时。

```powershell
dotnet publish .\src\SpiritualPivot.Desktop\SpiritualPivot.Desktop.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true
```
