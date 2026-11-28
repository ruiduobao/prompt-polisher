# AI 话语润色

一个 Windows 后台小工具。写好文字后，按 **Ctrl + Shift + Q**，程序会调用配置的模型，整理表达、修正错别字，并在合适时分点，随后将结果替换到当前输入框。

## 使用

1. 下载并运行 Windows 版程序。首次运行后，程序会驻留在任务栏右下角的通知区域，并默认设置为登录 Windows 时自动启动。
2. 在程序窗口中点击“编辑配置文件”，填写 Responses API 地址、密钥和模型名称后保存。
3. 在需要润色的输入框里写好内容，按 **Ctrl + Shift + Q** 并松开，等待完成。
4. 处理期间保持当前输入框和内容不变。若焦点或内容发生变化，程序会取消替换。

双击通知区域的图标可以打开主界面；关闭窗口会继续在后台运行。通过主界面的复选框可以关闭或开启开机自启动，右键通知区域图标可退出程序。相同快捷键若被其他程序占用，需要先解除冲突并重新打开本工具。

## 模型配置

配置文件位于 `%LOCALAPPDATA%\PromptPolisher\config.json`，可以直接用记事本编辑。程序每次开始润色时都会重新读取配置。示例：

```json
{
  "Endpoint": "http://127.0.0.1:8788/v1",
  "ApiKey": "YOUR_API_KEY",
  "Model": "hy4flash-free",
  "TimeoutSeconds": 120
}
```

`Endpoint` 是支持 OpenAI Responses API 的服务根地址，程序会请求其 `/responses` 路径。非本机地址必须使用 HTTPS。本机地址也可能通过网关将文字转发给其他模型服务，请按服务实际情况处理敏感内容。密钥以明文保存在当前用户的本地配置文件中，请勿将该文件分享或提交到代码仓库。

## 适用范围和注意事项

- 程序通过当前输入框的 `Ctrl+A`、`Ctrl+C` 和 `Ctrl+V` 读取及替换文字，兼容许多没有完整无障碍接口的应用。密码框和可识别的只读框不会被处理；少数禁止模拟按键或不支持这些快捷键的应用可能不兼容。若目标应用以管理员身份运行，通常需要用相同权限运行本工具。
- 润色文字会发送到配置的模型服务。程序要求模型保留事实、数字、约束和原有语气，但模型仍可能出错，使用前请核对结果，尤其是姓名、数字和重要条件。
- 全框替换可能影响光标位置或撤销记录，富文本编辑器中的格式也可能被转换为纯文本。若希望保留原文和格式，使用前请先自行备份。
- 润色时程序会临时使用剪贴板并尝试恢复原内容；Windows 剪贴板历史或其他剪贴板管理程序可能记录临时内容。若原剪贴板包含无法保存的特殊格式，程序会取消操作；可以先手动复制一段普通文字后再试。
- 快捷键请在需要处理的输入框内使用；请勿用于整个网页或其他只读页面。程序只在按下快捷键后处理当前焦点，本身不保存输入历史。

## 从源码构建

需要 Windows 和 .NET 8 SDK。在项目根目录运行：

```powershell
dotnet publish .\src\PromptPolisher\PromptPolisher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

生成的程序位于 `src\PromptPolisher\bin\Release\net8.0-windows\win-x64\publish\`。单文件构建自带运行时，无需另行安装 .NET。

## 卸载

在主界面取消勾选“登录 Windows 时自动启动”，通过托盘菜单退出，然后删除程序文件；如需删除本地配置，可同时删除 `%LOCALAPPDATA%\PromptPolisher`。

## 许可

[MIT](LICENSE)
