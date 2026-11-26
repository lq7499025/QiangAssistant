$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut([System.IO.Path]::Combine([Environment]::GetFolderPath("Desktop"), "强哥小秘.lnk"))
$lnk.TargetPath = "C:\Users\Administrator\.zcode\workspace\default\QiangAssistant\src\QiangAssistant.App\bin\Debug\net8.0-windows10.0.19041.0\QiangAssistant.exe"
$lnk.WorkingDirectory = "C:\Users\Administrator\.zcode\workspace\default\QiangAssistant\src\QiangAssistant.App\bin\Debug\net8.0-windows10.0.19041.0"
$lnk.Description = "强哥小秘 - 桌面 AI 助手悬浮球"
$lnk.Save()
Write-Output "shortcut created"
