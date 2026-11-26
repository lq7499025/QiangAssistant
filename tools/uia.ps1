# GUI 验收助手：用 UIAutomation 找到并点击 WPF 元素（不依赖屏幕坐标，也不用 SendKeys）。
# 用法:
#   uia.ps1 find   <名称>     打印元素外框 X,Y,W,H（ASCII，便于脚本解析）
#   uia.ps1 invoke <名称>     对该元素执行 InvokePattern（菜单项、按钮）
#   uia.ps1 select <名称>     对该元素执行 SelectionItemPattern（页签：不吃前台焦点，被挡住也能选）
#   名称可用 ASCII 别名：rec-start=开始录屏，rec-stop=停止录屏
#   uia.ps1 rows             把当前桌面上所有「有名有姓」的后代元素导成 UTF-8 CSV，人工核对用
#   uia.ps1 settext          往元素里写字（ValuePattern）：文本走 -TextFile（UTF-8），别走命令行
#   加 -Control edit|button|text|window 改按控件类型认领（指令面板的输入框根本没有名字）
#   加 -Within <窗口名> 把查找收进那个窗口（别名 settings-win = 强哥小秘 · 设置）
#   加 -ProcId <pid> 把查找收进那个进程的所有顶层窗口（右键菜单是独立的弹出根，不在小球窗口底下）
# 结论一律以文件/截图为准：PowerShell 5.1 的控制台会把中文打成问号。
param(
    [Parameter(Mandatory = $true)][string]$Action,
    [string]$Name,
    [string]$Out = ".pack/uia-rows.csv",
    [string]$Within,
    [int]$ProcId = 0,
    [string]$Control,
    [string]$TextFile
)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

# -Control 用的类型表：键全小写，脚本调用方只用 ASCII。
$CTypes = @{
    "edit"   = [Windows.Automation.ControlType]::Edit
    "button" = [Windows.Automation.ControlType]::Button
    "text"   = [Windows.Automation.ControlType]::Text
    "window" = [Windows.Automation.ControlType]::Window
}

# 元素名是中文，而 PowerShell 5.1 的命令行/控制台对中文极不友好（gui.ps1 那份就要带 BOM）。
# 这里留几个纯 ASCII 别名给脚本调用，名字改了在这一处改。
$Alias = @{
    "rec-start" = "开始录屏"
    "rec-stop"  = "停止录屏"
    "history"   = "任务历史"
    "hist-win"  = "强哥小秘 · 最近任务"
    "folder-dlg" = "选择录屏保存位置"
    "cancel"    = "取消"
    "confirm"   = "确定"
    "settings"  = "设置"
    "settings-win" = "强哥小秘 · 设置"
    "close"     = "关闭"
    "reveal"    = "打开所在文件夹"
    "plan-win"  = "强哥小秘 · 录屏"
    "plan-full" = "全屏"
    "plan-region" = "自定义区域"
    "plan-window" = "窗口"
    "plan-start" = "开始录制"
    "plan-mic"   = "收麦克风声音（默认不收，只录画面）"
    "plan-icons" = "隐藏桌面图标"
    "plan-taskbar" = "隐藏任务栏"
    "diag-tab"    = "诊断"
    "diag-gen"    = "生成诊断文档"
    "guide-tab"   = "使用教程"
}
if ($Name -and $Alias.ContainsKey($Name)) { $Name = $Alias[$Name] }
if ($Within -and $Alias.ContainsKey($Within)) { $Within = $Alias[$Within] }

function Get-Cond {
    # 指令面板的输入框既没有 Name 也没有 AutomationId，按名字找永远 MISSING，只能按控件类型认领。
    if ($Control) {
        $ct = $CTypes[$Control.ToLower()]
        if ($ct -eq $null) { throw "未知控件类型 $Control" }
        return New-Object Windows.Automation.PropertyCondition(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, $ct)
    }
    return New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::NameProperty, $Name)
}

function Find-Element($cond) {
    # -Within 把搜索收进某一个窗口子树：桌面上叫「关闭」的按钮不止一个，
    # 全桌面搜会先命中浏览器标签页的关闭按钮，一点就把用户的网页关掉。
    $root = [Windows.Automation.AutomationElement]::RootElement
    if ($Within) {
        $wcond = New-Object Windows.Automation.PropertyCondition(
            [Windows.Automation.AutomationElement]::NameProperty, $Within)
        $w = $root.FindFirst([Windows.Automation.TreeScope]::Children, $wcond)
        if ($w -eq $null) { return $null }
        $root = $w
    } elseif ($ProcId -gt 0) {
        # 右键菜单是进程自己的弹出根，不在小球那个窗口底下，所以按进程收：
        # 叫「设置」的东西在别的用户应用里也有，收到本进程才敢 invoke。
        $roots = $root.FindAll([Windows.Automation.TreeScope]::Children,
            [Windows.Automation.PropertyCondition]::TrueCondition) |
            Where-Object { $_.Current.ProcessId -eq $ProcId }
        foreach ($r in $roots) {
            $e = $r.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
            if ($e -ne $null) { return $e }
        }
        return $null
    }
    return $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
}

switch ($Action) {
    "find" {
        $e = Find-Element (Get-Cond)
        if ($e -eq $null) { Write-Output "MISSING"; exit 1 }
        $r = $e.Current.BoundingRectangle
        Write-Output ("{0},{1},{2},{3}" -f [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height)
    }
    "invoke" {
        $e = Find-Element (Get-Cond)
        if ($e -eq $null) { Write-Output "MISSING"; exit 1 }
        $pat = $null
        if (-not $e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) {
            Write-Output "NO-INVOKE-PATTERN"; exit 2
        }
        $pat.Invoke()
        Write-Output "invoked"
    }
    "select" {
        # TabItem 没有 InvokePattern，只有 SelectionItemPattern；而且它不受前台窗口抢焦点的影响，
        # 比"按坐标点一下页签"可靠得多（设置窗在别的窗口后面时点坐标会点到别人身上）。
        $e = Find-Element (Get-Cond)
        if ($e -eq $null) { Write-Output "MISSING"; exit 1 }
        $pat = $null
        if (-not $e.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) {
            Write-Output "NO-SELECTION-PATTERN"; exit 2
        }
        $pat.Select()
        Write-Output "selected"
    }
    "toggle" {
        # CheckBox 没有 InvokePattern，只有 TogglePattern；点坐标会被小球那种 Topmost 窗挡住。
        $e = Find-Element (Get-Cond)
        if ($e -eq $null) { Write-Output "MISSING"; exit 1 }
        $pat = $null
        if (-not $e.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$pat)) {
            Write-Output "NO-TOGGLE-PATTERN"; exit 2
        }
        $pat.Toggle()
        Write-Output ("toggled:" + $pat.Current.ToggleState)
    }
    "settext" {
        # 用 ValuePattern 写入，不用 SendKeys：SendKeys 打的是前台焦点，
        # 焦点被别人抢走时字就进了别人的输入框（这是这个工具存在的第一条理由）。
        $e = Find-Element (Get-Cond)
        if ($e -eq $null) { Write-Output "MISSING"; exit 1 }
        if (-not $TextFile) { Write-Output "NO-TEXTFILE"; exit 3 }
        if (-not (Test-Path $TextFile)) { Write-Output "NO-TEXTFILE"; exit 3 }
        $txt = [IO.File]::ReadAllText($TextFile, [Text.Encoding]::UTF8)
        if ($txt.Length -gt 0 -and $txt[0] -eq [char]0xFEFF) { $txt = $txt.Substring(1) }
        $txt = $txt.Trim([char]0x0D, [char]0x0A, [char]0x20)
        $pat = $null
        if (-not $e.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$pat)) {
            Write-Output "NO-VALUE-PATTERN"; exit 2
        }
        $pat.SetValue($txt)
        # 只回长度：中文回到控制台会变成问号，等于没报
        Write-Output ("set:" + $txt.Length)
    }
    "rows" {
        $sb = New-Object System.Text.StringBuilder
        $cond = New-Object Windows.Automation.PropertyCondition(
            [Windows.Automation.AutomationElement]::IsOffscreenProperty, $false)
        $scope = [Windows.Automation.TreeScope]::Descendants
        $roots = @([Windows.Automation.AutomationElement]::RootElement.FindAll(
            [Windows.Automation.TreeScope]::Children, $cond))
        if ($ProcId -gt 0) {
            # 只导本进程的顶层窗：全桌面 Descendants 会把别人应用的元素也拉进来，慢且没法核对
            $roots = @([Windows.Automation.AutomationElement]::RootElement.FindAll(
                [Windows.Automation.TreeScope]::Children,
                [Windows.Automation.PropertyCondition]::TrueCondition) |
                Where-Object { $_.Current.ProcessId -eq $ProcId })
            $roots2 = @()
            foreach ($r in $roots) {
                $roots2 += @($r.FindAll($scope, $cond))
            }
            $roots = $roots2
        }
        foreach ($e in $roots) {
            $r = $e.Current.BoundingRectangle
            # 桌面上总有元素报空矩形（X=NaN），[int] 转换当场抛异常，整份导出就没了
            if ([double]::IsNaN($r.X) -or [double]::IsInfinity($r.X) -or [double]::IsNaN($r.Width)) {
                [void]$sb.AppendFormat("{0}|{1}|`r`n", $e.Current.ControlType.ProgrammaticName, $e.Current.Name)
                continue
            }
            [void]$sb.AppendFormat("{0}|{1}|{2},{3},{4},{5}`r`n",
                $e.Current.ControlType.ProgrammaticName, $e.Current.Name,
                [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height)
        }
        [IO.File]::WriteAllText($Out, $sb.ToString(), [Text.Encoding]::UTF8)
        Write-Output "wrote $Out"
    }
    default { throw "未知动作 $Action" }
}
