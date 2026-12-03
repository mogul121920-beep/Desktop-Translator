# 桌面翻译

Windows 11 x64托盘工具，使用DeepSeek Flash将英文划词翻译为简体中文。此仓库提供 v0.1.13 的 WPF 源码、验收程序和可公开的合成样本。

## 运行

1. 如托盘已有旧版运行，先从其菜单退出。在仓库的 Releases 页面下载并完整解压 Windows x64 ZIP，运行同一目录下的`DesktopTranslator.exe`。启动后右下角会显示「桌面翻译已启动」，约 1 秒后自动关闭，程序仍在托盘运行。运行需要x64版.NET 10 Desktop Runtime。 [微软下载页](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)
2. 首次运行在「DeepSeek设置」中保存自己的API Key。也可以从通知区域的「桌面翻译」托盘菜单打开设置。
3. 在有可选文字的应用中选中英文，按`Alt+T`，然后在悬浮窗查看或复制译文。需要自行输入原文时，点击浮窗左下角或托盘菜单的「手动粘贴」。
4. 点击翻译浮窗外的网页、PDF 或桌面，浮窗即隐藏，原点击仍然有效；框内可继续选中或复制译文。
5. 从托盘菜单选择「退出」可结束常驻进程。

每次翻译由热键或「翻译」按钮触发。客户端将待译文本发往DeepSeek官方HTTPS接口，API Key保存在Windows凭据管理器，选区和译文仅留在内存。 [DeepSeek接口文档](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion/)

## 网页和 PDF 取词

在 Edge、Chrome 等 Chromium 浏览器中，普通网页的焦点检查失败时，插件会尝试直接读取已高亮的 HTML 正文。该备用方式不触发复制；鼠标需在高亮范围附近，密码框、无法验证的选区和 PDF 不使用此方式。

Microsoft Edge、Chrome 及受支持的 PDF 阅读器使用当前窗口新复制的文字作为送译原文。插件确认焦点不在密码框后，不再等待读取选区坐标才发出复制；只接受来自前台阅读器的新剪贴板文字，并恢复原剪贴板。不再按名称白名单限制应用注册的剪贴板格式，而是在确认有可复制的 Windows 内存数据后才备份。仍会跳过无法备份的特殊对象，并保留手动粘贴入口。不会使用相邻文字或旧剪贴板内容代替选区。

选区中的常见 PDF 连字（例如 ﬁ）会还原成普通字母；同一句英文因排版跨行时会自动接起来；明确的排版断词会合并，常见词内连字符如 few-shot 会保留。空行分段保留，不补写选区外的文字。扫描版 PDF 没有可选文字、图表标签复制成乱码时，改用下面的截图识别。

浮窗显示送译原文以便核对。系统报告的选区文字与复制结果一致时，使用该选区的坐标定位浮窗，空间不足时自动换边。缺少可核实的坐标时，使用源窗口内的位置。

## 图表与扫描件截图识别

1. 在 PDF 或图片窗口中按 `Alt+Q`，拖动框选要读取的英文。按 `Esc` 取消。如果快捷键被占用，从托盘点击「框选截图」。
2. 松开鼠标后，识别出的文字会填到「手动翻译」窗口。核对并修改原文，再点「翻译」。截图和识别在电脑本地处理，不会把图片发给 DeepSeek，也不占用剪贴板。
3. 已经有截图时，仍可从托盘点击「识别剪贴板截图」，或打开「手动粘贴」点击「识别截图」。

英文模型随 ZIP 一起发布。OCR 读取的是图中的文字，不解释箭头、结构图或公式含义。截图可能混入图线时，界面会提示缩小框选或先修正原文。识别或翻译尚未完成时会提示稍后再截图；新的截图识别失败时不会保留未编辑的上次识别结果，但手动编辑的原文会保留。如果 OCR 提示无法启动，检查 `tessdata` 文件夹及 [Visual C++ x64 运行库](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist)。

## 源码目录

源码位于 src/DesktopTranslator。App.xaml 和 App.xaml.cs 是应用入口，其余按职责分组：

- Capture：读取选区、备份剪贴板、框选截图和本地 OCR。
- Translation：翻译请求、文字整理、公式保护和翻译错误处理。
- Views：翻译浮窗、手动翻译、设置和启动提示。每个窗口仍保留 XAML 与配对的 C# 文件。
- Windows：Windows 系统接口、全局热键和本地凭据。

Assets、tessdata 和 licenses 分别存放应用资源、OCR 模型和第三方许可。

## 构建与验证

安装.NET 10 SDK后，在项目目录运行以下命令。项目使用Windows桌面运行时和系统API。

```powershell
dotnet build .\src\DesktopTranslator\DesktopTranslator.csproj -c Release
dotnet run --project .\tests\DesktopTranslator.Checks -c Release
dotnet publish .\src\DesktopTranslator\DesktopTranslator.csproj -c Release -r win-x64 --self-contained false -p:EnableRuntimePackDownload=false -o .\artifacts\win-x64-v0.1.13
```

自动检查覆盖错误行拦截、复制失败处理、翻译请求和选区定位。`--overlay-dismiss` 用两个测试窗验证框内点击保留浮窗、框外点击隐藏且传到下方窗口。`--selection`可复测子控件报空、正文有选区和密码框拦截。`--clipboard`会锁住剪贴板，验证文本、HTML、图片及第三方截图格式，并在解锁前还原原内容。

### 公开测试样本

以下样本全部由代码绘制或人工编写，不取自真实论文、截图、网页、账号或剪贴板。

- [双栏 PDF](tests/fixtures/Synthetic%20Selection%20Fixture.pdf)：在 Edge 中可分别选中单词 calibration、短语 calibration drift 和完整句子 The monitor detects calibration drift during warmup. 核对不能串到右栏。也可选中由两行组成的 The panel displays... 句子，验证软换行。
- [本地 HTML](tests/fixtures/Synthetic%20Web%20Selection%20Fixture.html)：用于测试标题、段落、无选区和模拟密码框。此页面不加载外部资源。
- [合成 OCR 图](tests/fixtures/synthetic-ocr.png)：图片由 WPF 排版生成，不是屏幕截图。预期英文为 Signal Mixer。

若要复测图像裁片，可在仓库根目录执行：

```powershell
dotnet run --project .\tests\DesktopTranslator.Checks -c Release -- --ocr-region .\tests\fixtures\synthetic-ocr.png 0 0 330 50
```

若要重新生成样本：

```powershell
python .\tests\fixtures\generate_pdf.py
dotnet run --project .\tests\DesktopTranslator.Checks -c Release -- --write-ocr-fixture .\tests\fixtures\synthetic-ocr.png
```

默认验收使用模拟服务，不需要 API Key，也不会调用 DeepSeek。只有显式使用 --live、--live-word 或 --live-formula 才会调用服务；请用环境变量传入你自己的 API Key，不要把密钥写入文件或提交到仓库。--clipboard 和桌面交互检查也要显式启动。
