# Uses the published app the way a user would and takes screenshots. It turns a real tweak on and off again, so only run
# it on a PC you can throw away. A mistake in the XAML only shows up here, because the unit tests never open a window.
param([Parameter(Mandatory)] [string] $App, [Parameter(Mandatory)] [string] $Screenshots)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
New-Item -ItemType Directory -Force $Screenshots | Out-Null

# Tooltips, menus and dialogs can close while they are being read. That is no error, just a reason to look again.
function Test-Vanished($problem) {
    $problem.Exception.GetBaseException() -is [System.Windows.Automation.ElementNotAvailableException]
}

function Wait-For([string] $what, [scriptblock] $condition, [int] $seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if ($process.HasExited) { throw "KASPAR.exe exited with code $($process.ExitCode) while waiting for: $what" }
        $found = try { & $condition } catch { if (Test-Vanished $_) { $null } else { throw } }
        if ($found) { Write-Host "OK: $what"; return $found }
        Start-Sleep -Milliseconds 500
    } until ((Get-Date) -gt $deadline)
    Save-Screenshot 'failed'
    throw "Not found: $what"
}

function Save-Screenshot([string] $name) {
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    [System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $bitmap.Save((Join-Path (Resolve-Path $Screenshots) "$name.png"))
}

# All names on screen that match, as elements. Menus open in a window of their own, so every window of the app counts.
function Find-Named([string] $pattern, [switch] $AlsoOffscreen) {
    $ofApp = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $process.Id)
    $automation::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $ofApp) |
        ForEach-Object {
            try { $_.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition) }
            catch { if (-not (Test-Vanished $_)) { throw } }
        } |
        Where-Object {
            try { $_.Current.Name -like $pattern -and ($AlsoOffscreen -or -not $_.Current.IsOffscreen) }
            catch { if (Test-Vanished $_) { $false } else { throw } }
        }
}

# How many tweaks the text under the title counts as on. Windows may have some of them on from the start.
function Get-OnCount {
    $summary = Find-Named '* of * tweaks on' | Select-Object -First 1
    if ($summary) { [int] $summary.Current.Name.Split(' ')[0] } else { -1 }
}

function Click-Button([string] $name, [string] $type = 'Button', [int] $seconds = 30) {
    $button = Wait-For "$type '$name'" {
        Find-Named $name | Where-Object { $_.Current.ControlType.ProgrammaticName -eq "ControlType.$type" } | Select-Object -First 1
    } $seconds
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# UI Automation for .NET cannot open a right-click menu, so this uses the real mouse.
Add-Type -Namespace Native -Name Mouse -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, uint data, System.IntPtr extra);
'@
function RightClick-Text([string] $name) {
    $text = Wait-For "text '$name'" {
        Find-Named $name | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' } | Select-Object -First 1
    }
    # Right after a search the cards still move, and the click would land next to the text.
    $area = Wait-For "'$name' to stop moving" {
        $before = $text.Current.BoundingRectangle
        Start-Sleep -Milliseconds 400
        if ($text.Current.BoundingRectangle -eq $before) { $before }
    }
    [Native.Mouse]::SetCursorPos($area.X + $area.Width / 2, $area.Y + $area.Height / 2) | Out-Null
    [Native.Mouse]::mouse_event(0x0008, 0, 0, 0, 0) # right button down
    [Native.Mouse]::mouse_event(0x0010, 0, 0, 0, 0) # right button up
}

# Files for the Free Up Space tool: an old one it has to delete and a new one it has to keep.
$oldFile = Join-Path $env:LOCALAPPDATA 'Temp\kaspar-ui-check-old.tmp'
$newFile = Join-Path $env:LOCALAPPDATA 'Temp\kaspar-ui-check-new.tmp'
foreach ($file in $oldFile, $newFile) { [IO.File]::WriteAllBytes($file, [byte[]]::new(3MB)) }
[IO.File]::SetCreationTime($oldFile, (Get-Date).AddDays(-3))
[IO.File]::SetLastWriteTime($oldFile, (Get-Date).AddDays(-3))
# A browser profile for the same tool. Vivaldi is not on this machine.
$browserProfile = Join-Path $env:LOCALAPPDATA 'Vivaldi\User Data\Default'
$browserCache = Join-Path $browserProfile 'Cache\Cache_Data\f_000001'
$browserCookies = Join-Path $browserProfile 'Network\Cookies'
foreach ($file in $browserCache, $browserCookies, (Join-Path $browserProfile 'Preferences')) {
    New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
    [IO.File]::WriteAllBytes($file, [byte[]]::new(1MB))
}

# A program for the Startup Apps tool to find. The machine is thrown away afterwards.
$startupName = 'KASPAR UI check'
$currentVersion = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
if (-not (Test-Path "$currentVersion\Run")) { New-Item "$currentVersion\Run" -Force | Out-Null }
Set-ItemProperty "$currentVersion\Run" $startupName '"C:\Windows\System32\notepad.exe"'

# The same as a scheduled task. Other tasks of the machine can push rows below the visible part of the list.
$taskName = 'A KASPAR check task'
Register-ScheduledTask $taskName -Trigger (New-ScheduledTaskTrigger -AtLogOn) `
    -Action (New-ScheduledTaskAction 'C:\Windows\System32\notepad.exe') | Out-Null

# A command for the Right-Click Menu Items tool.
$menuName = 'KASPAR UI check menu'
$menuKey = 'HKCU:\Software\Classes\Directory\shell\KasparUiCheck'
New-Item "$menuKey\command" -Force -Value '"C:\Windows\System32\notepad.exe" "%1"' | Out-Null
Set-ItemProperty $menuKey 'MUIVerb' 'KASPAR UI &check menu'

# An app for the Uninstall Apps tool. Windows accepts it as a plain folder once unsigned apps are allowed.
$appName = 'KASPAR UI check app'
$appFolder = Join-Path $env:LOCALAPPDATA 'kaspar-ui-check-app'
New-Item -ItemType Directory -Force $appFolder | Out-Null
Copy-Item 'C:\Windows\System32\where.exe' (Join-Path $appFolder 'app.exe')
Copy-Item (Join-Path (Split-Path $App) 'Assets/kasparlogo.png') (Join-Path $appFolder 'logo.png')
Set-Content -Encoding utf8 (Join-Path $appFolder 'AppxManifest.xml') @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap desktop rescap">
  <Identity Name="KASPAR.UICheck" Publisher="CN=KASPAR" Version="1.0.0.0" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>$appName</DisplayName>
    <PublisherDisplayName>KASPAR</PublisherDisplayName>
    <Logo>logo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications>
    <Application Id="App" Executable="app.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="$appName" Description="$appName" BackgroundColor="transparent"
                          Square150x150Logo="logo.png" Square44x44Logo="logo.png" />
      <Extensions>
        <desktop:Extension Category="windows.startupTask" Executable="app.exe" EntryPoint="Windows.FullTrustApplication">
          <desktop:StartupTask TaskId="KasparUiCheck" Enabled="true" DisplayName="$appName" />
        </desktop:Extension>
      </Extensions>
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@
# In Windows PowerShell, because the Appx commands do not work in every version of PowerShell 7.
function Invoke-Appx([string] $command) {
    $modulePath = $env:PSModulePath
    try {
        $env:PSModulePath = $null # else it loads the modules of PowerShell 7
        powershell.exe -NoProfile -NonInteractive -Command $command
    } finally { $env:PSModulePath = $modulePath }
}
$unlock = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
if (-not (Test-Path $unlock)) { New-Item $unlock -Force | Out-Null }
Set-ItemProperty $unlock 'AllowDevelopmentWithoutDevLicense' 1 -Type DWord
Invoke-Appx "Add-AppxPackage -Register '$appFolder\AppxManifest.xml'" | Out-Host
$appInstalled = [bool] (Invoke-Appx '(Get-AppxPackage KASPAR.UICheck).Name')
if (-not $appInstalled) { Write-Warning 'The test app could not be installed, so removing an app and its start with Windows are not checked.' }

# Where Windows keeps whether the app starts at sign-in.
$appStartup = $null
if ($appInstalled) {
    $family = Invoke-Appx '(Get-AppxPackage KASPAR.UICheck).PackageFamilyName'
    $appStartup = "HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\$family\KasparUiCheck"
    $state = (Get-ItemProperty $appStartup -ErrorAction Ignore).State
    Write-Host "State of the startup task that Windows wrote: '$state'"
    if ($null -eq $state) { Write-Warning 'Windows did not write a state for the startup task, so the check writes it.' }
    if (-not (Test-Path $appStartup)) { New-Item $appStartup -Force | Out-Null }
    Set-ItemProperty $appStartup 'State' 2 -Type DWord
}

$process = Start-Process $App -PassThru
$window = Wait-For 'main window' {
    $process.Refresh()
    if ($process.MainWindowTitle -eq 'KASPAR') { $automation::FromHandle($process.MainWindowHandle) }
} 60
foreach ($asset in 'kasparlogo.png', 'AppIcon.ico') {
    if (-not (Test-Path (Join-Path (Split-Path $App) "Assets/$asset"))) { throw "$asset is missing in the published app." }
}
Wait-For 'summary of enabled tweaks' { Find-Named '* of 47 tweaks on' } | Out-Null
$onAtStart = Get-OnCount
Wait-For 'cards of the first category, which is open on a new PC' { Find-Named 'Remove Lock Screen Ads' } | Out-Null
Save-Screenshot '1-start'

# A second KASPAR would overwrite what the first one saved for Revert, so it only shows the first one's window.
$second = Start-Process $App -PassThru
if (-not $second.WaitForExit(30000)) { throw 'A second KASPAR keeps running next to the first one.' }
if ($process.HasExited) { throw 'Starting KASPAR a second time closed the first one.' }
Write-Host 'OK: only one KASPAR runs'

$searchBox = Wait-For 'search box' {
    $byId = [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'SearchBox')
    $isEdit = [System.Windows.Automation.PropertyCondition]::new(
        $automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $box = $window.FindFirst($descendants, $byId)
    if ($box) { $box.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $isEdit) }
}
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('end task')
Wait-For 'the matching tweak' { Find-Named 'Enable End Task' } | Out-Null
if (Find-Named 'Remove ask Copilot') { throw 'The search shows a tweak that does not match.' }
Save-Screenshot '2-search'

Click-Button 'What Enable End Task changes'
Wait-For 'registry path in the details' { Find-Named 'HKEY_CURRENT_USER\*TaskbarDeveloperSettings' } | Out-Null
Wait-For 'details of a tweak that is off' { Find-Named 'Now: not set*When on: 1*' } | Out-Null
Save-Screenshot '3-details'
Click-Button 'Run'
Click-Button 'Done - Close'
Wait-For 'summary counts the tweak' { (Get-OnCount) -eq $onAtStart + 1 } | Out-Null

Click-Button 'What Enable End Task changes'
Click-Button 'Revert'
Click-Button 'Done - Close'

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no such tweak')
Wait-For 'message for a search without a match' { Find-Named 'No tweaks match*' } | Out-Null

Click-Button 'History'
Wait-For 'the run in the history' { Find-Named '*Run: Enable End Task' } | Out-Null
Wait-For 'the revert in the history' { Find-Named '*Revert: Enable End Task' } | Out-Null
Save-Screenshot '4-history'
# By id, because the window's own close button has the same name.
$close = Wait-For 'close button of the history' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}
$close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('taskbar')
Wait-For 'the File Explorer and taskbar category' { Find-Named 'Show Hidden Files' } | Out-Null
Save-Screenshot '5-explorer-and-taskbar'
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')

# As text, because Wait-For would take the number 0 for "not found".
$onBefore = [int] (Wait-For 'summary before the preset' { $count = Get-OnCount; if ($count -ge 0) { "$count" } })
Click-Button 'Presets'
Wait-For 'the presets' { Find-Named 'Less ads and tracking' } | Out-Null
Save-Screenshot '6-presets'
Click-Button 'Gaming' 'MenuItem'
$box = Wait-For 'a tweak of the preset' {
    Find-Named 'Disable Setup Reminders: *On' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
Save-Screenshot '7-preset-preview'
$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
$apply = Wait-For 'apply button' { Find-Named 'Apply (*' | Select-Object -First 1 }
$chosen = [int] ($apply.Current.Name -replace '\D')
Click-Button 'Apply (*'
Click-Button 'Done - Close'
Wait-For "summary counts the $chosen tweaks left in the preset" { (Get-OnCount) -eq $onBefore + $chosen } | Out-Null
Save-Screenshot '8-end'

# "Only enabled" opens every category. Afterwards those that were closed before have to close again.
# With the keyboard, because a toggle from outside may not count as a click.
$onlyOn = Wait-For 'the button Only enabled' { Find-Named 'Only enabled' | Select-Object -First 1 }
$onlyOn.SetFocus()
[System.Windows.Forms.SendKeys]::SendWait(' ')
# A tweak of the preset in a category that is closed on a new PC. A closed category has no cards, not even offscreen.
$closedCard = 'What Disable Game Recording changes'
Wait-For 'an enabled tweak in a closed category' { Find-Named $closedCard -AlsoOffscreen } | Out-Null
$onlyOn.SetFocus()
[System.Windows.Forms.SendKeys]::SendWait(' ')
Wait-For 'the category to close again' { -not (Find-Named $closedCard -AlsoOffscreen) } | Out-Null

Click-Button 'Go to System & Performance'
Wait-For 'the card of a tool after a click in the sidebar' { Find-Named 'Open Startup Apps' } | Out-Null
Start-Sleep -Seconds 1 # until it has stopped scrolling
Save-Screenshot '9-sidebar'
Click-Button 'Open Startup Apps'
$toggle = $null
$switch = Wait-For 'switch of the startup program' {
    Find-Named "$startupName*" -AlsoOffscreen |
        Where-Object { $_.Current.Name -notlike "$appName*" -and $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } |
        Select-Object -First 1
}
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
$switch = Wait-For 'switch of the scheduled task' {
    Find-Named "$taskName*" -AlsoOffscreen |
        Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
}
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
$turnedOff = "$taskName, $startupName"
if ($appInstalled) {
    $switch = Wait-For 'switch of the packaged app' {
        Find-Named "$appName*" -AlsoOffscreen |
            Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
    }
    $switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    $turnedOff += ", $appName"
}
Start-Sleep -Seconds 1
Save-Screenshot '10-startup-apps'
Click-Button 'Save'
Wait-For 'result in the status line' { Find-Named "Startup Apps: turned off $turnedOff" } | Out-Null
if ((Get-ScheduledTask $taskName).State -ne 'Disabled') { throw 'The scheduled task is not turned off.' }
if ($appInstalled -and (Get-ItemProperty $appStartup).State -ne 1) { throw 'The packaged app is not turned off.' }
$state = (Get-ItemProperty "$currentVersion\Explorer\StartupApproved\Run").$startupName
if ($state[0] -ne 3) { throw "The startup program is not turned off: $state" }

# The camera, for desktop programs and for the test app. A server may have it off for the whole PC, and then the switches are off too.
$consent = 'Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam'
function Set-Consent([string] $key, [string] $value) {
    if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }
    Set-ItemProperty $key 'Value' $value
}
if ((Get-ItemProperty "HKLM:\$consent" -ErrorAction Ignore).Value -eq 'Deny') { Set-Consent "HKLM:\$consent" 'Allow' }
foreach ($key in "HKCU:\$consent", "HKCU:\$consent\NonPackaged") { Set-Consent $key 'Allow' }
$cameraKeys = [ordered] @{ 'desktop programs' = "HKCU:\$consent\NonPackaged" }
if ($appInstalled) {
    Set-Consent "HKCU:\$consent\$family" 'Allow'
    $cameraKeys[$appName] = "HKCU:\$consent\$family"
}
$program = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("$consent\NonPackaged\C:#Windows#System32#notepad.exe")
foreach ($name in 'LastUsedTimeStart', 'LastUsedTimeStop') {
    $program.SetValue($name, (Get-Date).ToFileTime(), [Microsoft.Win32.RegistryValueKind]::QWord)
}
$program.Close()
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('app permissions')
Click-Button 'Open App Permissions'
Wait-For 'the program that used the camera' { Find-Named 'Used by: *notepad (*' -AlsoOffscreen } | Out-Null
foreach ($name in $cameraKeys.Keys) {
    $switch = Wait-For "camera switch of $name" {
        Find-Named "Camera: $name*" -AlsoOffscreen |
            Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
    }
    $switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
}
Start-Sleep -Seconds 1
Save-Screenshot '28-app-permissions'
Click-Button 'Save'
$expected = ($cameraKeys.Keys | ForEach-Object { "Camera for $_" }) -join ', '
Wait-For 'the permissions in the status line' { Find-Named "App Permissions: turned off $expected" } | Out-Null
foreach ($key in $cameraKeys.Values) {
    if ((Get-ItemProperty $key).Value -ne 'Deny') { throw "The camera is not turned off in $key" }
}
if ((Get-ItemProperty "HKCU:\$consent").Value -ne 'Allow') { throw 'The camera is turned off for all apps.' }

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('right-click menu items')
foreach ($expected in 'hidden', 'shown') {
    Click-Button 'Open Right-Click Menu Items'
    $switch = Wait-For 'switch of the menu entry' {
        Find-Named "$menuName*" |
            Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
    }
    $switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Seconds 1
    Save-Screenshot "23-right-click-menu-items-$expected"
    Click-Button 'Save'
    Wait-For "'$expected' in the status line" { Find-Named "Right-Click Menu Items: $expected $menuName" } | Out-Null
    $isHidden = (Get-Item $menuKey).GetValueNames() -contains 'LegacyDisable'
    if ($isHidden -ne ($expected -eq 'hidden')) { throw "The menu entry is not $expected." }
}

# From a search without a match, so the click also has to end the search.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no such tweak')
Wait-For 'the search before the click in the sidebar' { Find-Named 'No tweaks match*' } | Out-Null
Click-Button 'Go to Privacy & Ads'
Wait-For 'the cards after the search has ended' { Find-Named 'Remove Lock Screen Ads' } | Out-Null
# This card is too far down to be on screen without a search.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('recall snapshots')
Click-Button 'What Disable Recall Snapshots changes'
Click-Button 'Run'
Click-Button 'Done - Close'
Wait-For 'the restart bar' { Find-Named 'Restart the PC to finish' } | Out-Null
Save-Screenshot '11-restart-bar'

Click-Button 'This PC'
Wait-For 'the processor in This PC' { Find-Named 'Processor' } | Out-Null
Save-Screenshot '12-this-pc'
Click-Button 'Copy'
Wait-For 'confirmation of the copy' { Find-Named 'Copied' } | Out-Null
$copied = Get-Clipboard -Raw
if ($copied -notlike '*Tweaks on: *Disable Recall Snapshots*') { throw "Not the expected text on the clipboard: $copied" }
$close = Wait-For 'close button of This PC' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}
$close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# By search, because the card can be below the visible part of its category.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('free up space')
Click-Button 'Open Free Up Space'
Wait-For 'the size of everything that is ticked' { Find-Named 'Delete * ?B' } 120 | Out-Null
$caches = Wait-For 'checkbox of the browser caches' {
    Find-Named 'Browser caches' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
$caches.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Save-Screenshot '13-free-up-space'
Click-Button 'Delete * ?B'
Click-Button 'Done - Close' -seconds 120
Wait-For 'the freed space in the status line' { Find-Named 'Free Up Space: freed *' } | Out-Null
if (Test-Path $oldFile) { throw 'The old temporary file is still there.' }
if (-not (Test-Path $newFile)) { throw 'The new temporary file is gone too.' }
if (Test-Path $browserCache) { throw 'The browser cache is still there.' }
if (-not (Test-Path $browserCookies)) { throw 'The cookies are gone with the browser cache.' }

# A small drive for the space tool, because looking at all of C: takes minutes. Choosing it also stops the search on C:.
$spaceFolder = Join-Path $env:TEMP 'kaspar-ui-check-space'
New-Item -ItemType Directory -Force "$spaceFolder\Games\Saves" | Out-Null
[IO.File]::WriteAllBytes("$spaceFolder\Games\Saves\big.pak", [byte[]]::new(5MB))
[IO.File]::WriteAllBytes("$spaceFolder\film.mkv", [byte[]]::new(3MB))
subst.exe K: $spaceFolder
if ($LASTEXITCODE -ne 0) { throw 'The drive K: could not be made.' }
function Select-InBox([string] $box, [string] $item) {
    $found = Wait-For "list '$box'" {
        Find-Named $box | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ComboBox' } | Select-Object -First 1
    }
    $found.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    (Wait-For "'$item' in the list" {
        Find-Named $item | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem' } | Select-Object -First 1
    }).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('what uses my space')
Click-Button 'Open What Uses My Space'
Wait-For 'the progress on C:' { Find-Named '* files so far, *' } | Out-Null
Select-InBox 'Drive' 'K:'
Wait-For 'the size of the small drive' { Find-Named 'K:\ - 8.0 MB' } | Out-Null
Save-Screenshot '36-space'
Click-Button 'Games, 5.0 MB'
Click-Button 'Saves, 5.0 MB'
Wait-For 'the file in the folder' { Find-Named 'big.pak, 5.0 MB' } | Out-Null
Click-Button 'Up one folder'
Click-Button 'Up one folder'
Wait-For 'the drive again' { Find-Named 'K:\ - 8.0 MB' } | Out-Null
Select-InBox 'What to show' 'Largest files'
Wait-For 'the largest file of all folders' { Find-Named 'big.pak, 5.0 MB' } | Out-Null
Save-Screenshot '37-largest-files'
(Wait-For 'close button of the space tool' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
subst.exe K: /D

# Only reads. The drives of this machine are virtual, so just the size and the letter are sure to be there.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('bitlocker')
Click-Button 'Open Drives & BitLocker'
Wait-For 'the Windows drive' { Find-Named '*used for *C:*' } 120 | Out-Null
Wait-For 'the part about encryption' { Find-Named 'Encryption' -AlsoOffscreen } | Out-Null
Save-Screenshot '34-drives'
(Wait-For 'close button of the drives' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# A program that really crashed. Windows writes it down a moment later, and the tool only reads once.
$crashing = Start-Process powershell.exe '-NoProfile -Command [Environment]::FailFast(''KASPAR UI check'')' -WindowStyle Hidden -PassThru
Wait-For 'the crash in the event log' {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error'; Id = 1000 } -ErrorAction SilentlyContinue |
        Where-Object { $_.Properties[0].Value -eq 'powershell.exe' }
} 90 | Out-Null
if (-not $crashing.HasExited) { $crashing.Kill() }
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('crash history')
Click-Button 'Open Crash History'
Wait-For 'the crashed program' { Find-Named 'powershell.exe' -AlsoOffscreen } 120 | Out-Null
Wait-For 'how often it crashed' { Find-Named 'Crashed *, last on *' -AlsoOffscreen } | Out-Null
Save-Screenshot '35-crash-history'
(Wait-For 'close button of the crash history' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# A program that keeps the PC awake, and the timers that may wake it.
$awakeCode = @'
$kernel = Add-Type -PassThru -Namespace Native -Name Awake -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint state);'
$kernel::SetThreadExecutionState([uint32] 2147483649) # until changed, the PC
Start-Sleep -Seconds 600
'@
$awake = Start-Process powershell.exe "-NoProfile -EncodedCommand $([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($awakeCode)))" -WindowStyle Hidden -PassThru
Wait-For 'the program that keeps the PC awake' { (powercfg.exe /requests) -like '*powershell.exe*' } 60 | Out-Null
function Get-WakeTimers {
    if ((powercfg.exe /qh SCHEME_CURRENT SUB_SLEEP RTCWAKE | Out-String) -notmatch 'Current AC Power Setting Index: 0x([0-9a-f]+)') {
        throw 'The wake timers cannot be read.'
    }
    [Convert]::ToInt32($Matches[1], 16)
}
powercfg.exe /setacvalueindex SCHEME_CURRENT SUB_SLEEP RTCWAKE 1
powercfg.exe /setactive SCHEME_CURRENT
if ((Get-WakeTimers) -ne 1) { throw 'The wake timers could not be turned on for the check.' }
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('sleep & battery')
Click-Button 'Open Sleep & Battery'
Wait-For 'the program in the tool' { Find-Named 'powershell.exe' -AlsoOffscreen } 60 | Out-Null
$toggle = $null
$switch = Wait-For 'switch of the timers' {
    Find-Named 'Timers of programs and tasks*' -AlsoOffscreen |
        Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
} 120
Save-Screenshot '38-sleep'
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Click-Button 'Save'
Click-Button 'Done - Close'
Wait-For 'the result of the timers' { Find-Named 'Sleep & Battery: turned off Timers of programs and tasks' } | Out-Null
if ((Get-WakeTimers) -ne 0) { throw 'The wake timers are not turned off.' }
$awake.Kill()

# A website that leads somewhere else, as a virus would do it.
$hostsFile = 'C:\Windows\System32\drivers\etc\hosts'
$redirect = '203.0.113.7 kaspar-check.example.com'
[IO.File]::AppendAllText($hostsFile, "`r`n$redirect`r`n")
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('security check')
Click-Button 'Open Security Check'
$toggle = $null
$switch = Wait-For 'switch of the redirected website' {
    Find-Named 'kaspar-check.example.com*' -AlsoOffscreen |
        Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
} 120
Save-Screenshot '39-security-check'
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Click-Button 'Save'
Click-Button 'Done - Close'
Wait-For 'the result of the security check' { Find-Named 'Security Check: turned off kaspar-check.example.com' } | Out-Null
$lines = [IO.File]::ReadAllLines($hostsFile)
if ($lines -contains $redirect -or $lines -notcontains "# Turned off by KASPAR: $redirect") { throw 'The redirect is not turned off.' }

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('seconds')
$onBefore = [int] (Wait-For 'summary before the right-click menu' { $count = Get-OnCount; if ($count -ge 0) { "$count" } })
RightClick-Text 'Seconds in the Clock'
Wait-For 'the right-click menu' { Find-Named 'Turn on now' } | Out-Null
Save-Screenshot '14-right-click-menu'
Click-Button 'Turn on now' 'MenuItem'
Click-Button 'Done - Close'
Wait-For 'summary counts the tweak from the menu' { (Get-OnCount) -eq $onBefore + 1 } | Out-Null
RightClick-Text 'Seconds in the Clock'
Click-Button 'Turn off now' 'MenuItem'
Click-Button 'Done - Close'
Wait-For 'summary without the tweak from the menu' { (Get-OnCount) -eq $onBefore } | Out-Null

# Undo of a run from the status line.
Click-Button 'Presets'
Click-Button 'Power user' 'MenuItem'
Click-Button 'Apply (*'
Click-Button 'Done - Close'
Wait-For 'the undo button' { Find-Named 'Undo last run (*' } | Out-Null
Wait-For 'summary with the preset' { (Get-OnCount) -gt $onBefore } | Out-Null
Save-Screenshot '15-undo'
Click-Button 'Undo last run (*'
Click-Button 'Done - Close'
Wait-For 'summary after the undo' { (Get-OnCount) -eq $onBefore } | Out-Null
if (Find-Named 'Undo last run (*') { throw 'The undo button is still there after the undo.' }

# The policies for the AI in Windows apps, which have to be gone again after the undo.
$notepadPolicy = 'HKLM:\SOFTWARE\Policies\WindowsNotepad'
$paintPolicy = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint'
Click-Button 'Presets'
Click-Button 'Less AI' 'MenuItem'
Save-Screenshot '15-less-ai'
Click-Button 'Apply (*'
Click-Button 'Done - Close'
Wait-For 'the undo button for the AI preset' { Find-Named 'Undo last run (*' } | Out-Null
if ((Get-ItemProperty $notepadPolicy).DisableAIFeatures -ne 1) { throw 'The policy for Notepad is not set.' }
if ((Get-ItemProperty $paintPolicy).DisableCocreator -ne 1) { throw 'The policy for Paint is not set.' }
Click-Button 'Undo last run (*'
Click-Button 'Done - Close'
Wait-For 'summary after undoing the AI preset' { (Get-OnCount) -eq $onBefore } | Out-Null
if ($null -ne (Get-ItemProperty $notepadPolicy).DisableAIFeatures) { throw 'The policy for Notepad is still set.' }

# The same with the privacy preset, which has values of the user and of the PC.
$activityPolicy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System'
$explorerSettings = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
Click-Button 'Presets'
Click-Button 'Less ads and tracking' 'MenuItem'
Save-Screenshot '16-less-tracking'
Click-Button 'Apply (*'
Click-Button 'Done - Close'
Wait-For 'the undo button for the privacy preset' { Find-Named 'Undo last run (*' } | Out-Null
if ((Get-ItemProperty $activityPolicy).EnableActivityFeed -ne 0) { throw 'The policy for the activity history is not set.' }
if ((Get-ItemProperty $explorerSettings).Start_IrisRecommendations -ne 0) { throw 'The recommendations in Start are still on.' }
Click-Button 'Undo last run (*'
Click-Button 'Done - Close'
Wait-For 'summary after undoing the privacy preset' { (Get-OnCount) -eq $onBefore } | Out-Null
if ($null -ne (Get-ItemProperty $activityPolicy).EnableActivityFeed) { throw 'The policy for the activity history is still set.' }

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
Click-Button 'Go to Apps & Updates'
Start-Sleep -Seconds 1
Click-Button 'Pin Uninstall Apps to the top'
Wait-For 'the pin in the status line' { Find-Named 'Uninstall Apps is pinned*' } | Out-Null
$uiState = Get-Content -Raw (Join-Path $env:APPDATA 'KASPAR\ui-state.json') | ConvertFrom-Json
if ($uiState.Pinned -notcontains 'uninstallapps') { throw 'The pin is not saved.' }
Save-Screenshot '16-apps-and-updates'

Click-Button 'Open Uninstall Apps'
Wait-For 'the list of apps' { Find-Named '* can be removed.*' } 60 | Out-Null
Start-Sleep -Seconds 1 # until the icons are there
Save-Screenshot '17-uninstall-apps'
if ($appInstalled) {
    $filter = Wait-For 'filter box' {
        Find-Named 'Filter apps' |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' } | Select-Object -First 1
    }
    $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($appName)
    $box = Wait-For 'the test app in the list' {
        Find-Named $appName |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
    }
    $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Click-Button 'Uninstall (1)...'
    Wait-For 'the question before removing' { Find-Named 'Uninstall this app?' } | Out-Null
    Wait-For 'the one account in the question' { Find-Named "*only the account $env:USERNAME.*" } | Out-Null
    $everyone = Wait-For 'the choice for all accounts' {
        Find-Named 'Remove for all accounts on this PC' |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
    }
    $everyone.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-For 'the warning for all accounts' { Find-Named 'Everybody who uses this PC loses*' } | Out-Null
    Save-Screenshot '18-uninstall-question'
    Click-Button 'Uninstall now'
    Click-Button 'Done - Close' -seconds 120
    Wait-For 'the removed app in the status line' { Find-Named "Uninstall Apps: uninstalled for all accounts $appName" } | Out-Null
    if (Invoke-Appx '(Get-AppxPackage KASPAR.UICheck).Name') { throw 'The test app is still installed.' }
} else {
    $cancel = Wait-For 'cancel button' {
        Find-Named 'Cancel' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
    }
    $cancel.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# Pausing and resuming updates, then staying on this version of Windows and not.
# The search finds only this card, or the page could scroll away from it.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('pauses updates')
$updateSettings = 'HKLM:\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings'
$updatePolicy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
function Select-Update([string] $name) {
    Click-Button 'Open Windows Updates'
    $radio = Wait-For "choice '$name'" {
        Find-Named $name |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.RadioButton' } | Select-Object -First 1
    }
    $radio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
Select-Update 'Pause for 1 week'
Start-Sleep -Seconds 1
Save-Screenshot '24-windows-updates'
Click-Button 'Apply'
Wait-For 'the pause in the status line' { Find-Named 'Windows Updates: updates are paused until *' } | Out-Null
$values = Get-ItemProperty $updateSettings
$days = ([DateTimeOffset] $values.PauseUpdatesExpiryTime - [DateTimeOffset]::Now).TotalDays
if ($days -lt 6.9 -or $days -gt 7) { throw "Updates are paused until $($values.PauseUpdatesExpiryTime)." }
Select-Update 'Resume updates'
Start-Sleep -Seconds 1
Save-Screenshot '25-windows-updates-paused'
Click-Button 'Apply'
Wait-For 'the end of the pause in the status line' { Find-Named 'Windows Updates: updates are no longer paused' } | Out-Null
if ((Get-Item $updateSettings).GetValueNames() -like 'Pause*Time') { throw 'Something of the pause is left.' }
foreach ($expected in 'Windows stays on *', 'Windows may move to a newer version again') {
    Click-Button 'Open Windows Updates'
    $box = Wait-For 'the box for the version' {
        Find-Named 'Stay on Windows 1*' |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
    }
    $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Seconds 1
    Click-Button 'Apply'
    Wait-For "'$expected' in the status line" { Find-Named "Windows Updates: $expected" } | Out-Null
    $isLocked = (Test-Path $updatePolicy) -and (Get-Item $updatePolicy).GetValue('TargetReleaseVersion') -eq 1
    if ($isLocked -ne ($expected -like '*stays*')) { throw "The policy for the version does not fit: $expected" }
}
# A policy for another version, like the one that is left after an upgrade by hand.
if (-not (Test-Path $updatePolicy)) { New-Item -Path $updatePolicy -Force | Out-Null }
Set-ItemProperty $updatePolicy TargetReleaseVersion 1 -Type DWord
Set-ItemProperty $updatePolicy TargetReleaseVersionInfo '1909' -Type String
Click-Button 'Open Windows Updates'
$box = Wait-For 'the box for the other version' {
    Find-Named 'Keep the policy for 1909' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
Save-Screenshot '30-version-policy'
$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Click-Button 'Apply'
Wait-For 'the removed policy in the status line' { Find-Named 'Windows Updates: Windows may move to a newer version again' } | Out-Null
if ((Get-Item $updatePolicy).GetValueNames() -like 'TargetReleaseVersion*') { throw 'The policy for the other version is still there.' }
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
Start-Sleep -Seconds 1 # until all cards are back, or the page scrolls to where the next category was before

# The servers of the build machine are automatic, so choosing Automatic at the end puts them back.
function Select-Dns([string] $name) {
    Click-Button 'Open DNS Servers'
    $radio = Wait-For "choice '$name'" {
        Find-Named $name -AlsoOffscreen |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.RadioButton' } | Select-Object -First 1
    }
    $radio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
Click-Button 'Go to Network & Repair'
Start-Sleep -Seconds 1
# A double click on a tool that loads first. Two dialogs at once would close the app.
$open = Wait-For 'the button of the DNS tool' { Find-Named 'Open DNS Servers' | Select-Object -First 1 }
$invoke = $open.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$invoke.Invoke()
$invoke.Invoke()
$cancel = { Find-Named 'Cancel' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1 }
(Wait-For 'the DNS tool after a double click' $cancel).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Seconds 2
# If the second click only came when the dialog was there already, it counts as a new one.
$again = & $cancel
if ($again) { $again.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Get-DnsBox {
    Wait-For 'the box for encrypted lookups' {
        Find-Named 'Encrypt the lookups (DNS over HTTPS)' -AlsoOffscreen | Where-Object { $_.Current.IsEnabled } | Select-Object -First 1
    } 90
}
Select-Dns 'Cloudflare'
(Get-DnsBox).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Click-Button 'Compare speed'
Wait-For 'the end of the speed test' {
    Find-Named 'Compare speed' | Where-Object { $_.Current.IsEnabled } | Select-Object -First 1
} | Out-Null
Save-Screenshot '19-dns-servers'
Click-Button 'Apply'
Click-Button 'Done - Close'
$dnsResult = Wait-For 'the DNS result in the status line' { Find-Named 'DNS Servers*: *' | Select-Object -First 1 }
if ($dnsResult.Current.Name -like '*does not answer*on this network*') {
    Write-Warning 'The network of this machine blocks other DNS servers, so changing them is not checked.'
} else {
    if ($dnsResult.Current.Name -notlike 'DNS Servers: Cloudflare is now used for *; lookups are encrypted') { throw $dnsResult.Current.Name }
    if (-not (Get-DnsClientDohServerAddress -ServerAddress 1.1.1.1).AutoUpgrade) { throw 'Windows does not encrypt the lookups.' }
    if ((Get-DnsClientServerAddress -AddressFamily IPv4).ServerAddresses -notcontains '1.1.1.1') { throw 'Windows does not use the new servers.' }
    # Only the encryption changes, the servers stay.
    Click-Button 'Open DNS Servers'
    $toggle = (Get-DnsBox).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -ne 'On') { throw 'The DNS tool does not show that lookups are encrypted.' }
    $toggle.Toggle()
    Start-Sleep -Seconds 1
    Click-Button 'Apply'
    Click-Button 'Done - Close'
    Wait-For 'the end of the encryption in the status line' { Find-Named 'DNS Servers: *; lookups are no longer encrypted' } | Out-Null
    if ((Get-DnsClientDohServerAddress -ServerAddress 1.1.1.1).AutoUpgrade) { throw 'Windows still encrypts the lookups.' }

    # An address no provider in the list has first, so that Windows really gets what was typed.
    Select-Dns 'Your own servers'
    $box = Wait-For 'the box for own servers' { Find-Named 'Addresses of your own servers' -AlsoOffscreen | Select-Object -First 1 }
    $value = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $value.SetValue('1.1')
    Wait-For 'the hint about a wrong address' { Find-Named '1.1 is not an IP address.' -AlsoOffscreen } | Out-Null
    $value.SetValue('9.9.9.10, 1.1.1.1')
    Start-Sleep -Seconds 1
    Save-Screenshot '31-own-dns-servers'
    Click-Button 'Apply'
    Click-Button 'Done - Close'
    Wait-For 'own servers in the status line' { Find-Named 'DNS Servers: Your own servers are now used for *' } | Out-Null
    if ((Get-DnsClientServerAddress -AddressFamily IPv4).ServerAddresses -notcontains '9.9.9.10') { throw 'Windows does not use the typed servers.' }
    Select-Dns 'Automatic'
    Click-Button 'Apply'
    Click-Button 'Done - Close'
    Wait-For 'automatic servers in the status line' { Find-Named 'DNS Servers: Automatic is now used for *' } | Out-Null
    if ((Get-DnsClientServerAddress -AddressFamily IPv4).ServerAddresses -contains '1.1.1.1') { throw 'Windows still uses the new servers.' }
}

Set-Service Spooler -StartupType Manual # may be disabled on a server
$printJob = Join-Path $env:SystemRoot 'System32\spool\PRINTERS\99999.SPL'
Set-Content $printJob 'x'
Click-Button 'Open Fix Problems'
$box = Wait-For 'the printer problem' {
    Find-Named 'Printer does not print' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Save-Screenshot '20-fix-problems'
Click-Button 'Repair (1)'
Click-Button 'Done - Close' -seconds 120
Wait-For 'the repair in the status line' { Find-Named 'Fix Problems: repaired Printer does not print' } | Out-Null
if (Test-Path $printJob) { throw 'The print job is still there.' }
if ((Get-Service Spooler).Status -ne 'Running') { throw 'The print service does not run.' }

# DISM may take a while for the list and for the change.
function Test-Telnet { [bool] (dism.exe /Online /English /Get-FeatureInfo /FeatureName:TelnetClient | Select-String '^State : Enabled') }
$telnetBefore = Test-Telnet
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('windows features')
Click-Button 'Open Windows Features'
$switch = Wait-For 'the switch of the Telnet client' {
    Find-Named 'Telnet Client' -AlsoOffscreen |
        Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
} 120
Save-Screenshot '31-windows-features'
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Click-Button 'Save'
Click-Button 'Done - Close' -seconds 300
$expected = if ($telnetBefore) { 'off' } else { 'on' }
Wait-For 'the feature in the status line' { Find-Named "Windows Features: turned $expected Telnet Client*" } | Out-Null
if ((Test-Telnet) -eq $telnetBefore) { throw 'The Telnet client did not change.' }

# Off and on again. The print service was started above, and turning it on has to bring back how it started.
# It is off at the end, for the command that undoes everything.
$startBefore = (Get-Service Spooler).StartType
foreach ($expected in 'off', 'on', 'off') {
    $searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('background services')
    Click-Button 'Open Background Services'
    $switch = Wait-For 'the switch of the print service' {
        Find-Named 'Printing' -AlsoOffscreen |
            Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
    }
    if ($expected -eq 'off') { Save-Screenshot '32-background-services' }
    $switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Seconds 1
    Click-Button 'Save'
    Click-Button 'Done - Close' -seconds 150
    Wait-For 'the service in the status line' { Find-Named "Background Services: turned $expected Printing*" } | Out-Null
    $service = Get-Service Spooler
    if ($expected -eq 'off' -and ($service.StartType -ne 'Disabled' -or $service.Status -ne 'Stopped')) { throw 'The print service is not off.' }
    if ($expected -eq 'on' -and $service.StartType -ne $startBefore) { throw 'The print service does not start as before.' }
}

# A backup without the drivers, because SystemTests.cs already saves those. Nothing in it can be put back.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('reinstall')
Click-Button 'Open Back Up for Reinstall'
$box = Wait-For 'the box for the drivers' {
    Find-Named 'Drivers' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Save-Screenshot '26-backup'
Click-Button 'Back up (2)'
Click-Button 'Done - Close' -seconds 120
Wait-For 'the backup in the status line' { Find-Named 'Back Up for Reinstall: * program(s) listed*; *saved in *' } | Out-Null
$backup = Get-ChildItem ([Environment]::GetFolderPath('MyDocuments')) -Directory -Filter 'KASPAR backup *' | Select-Object -First 1
if (-not $backup) { throw 'There is no folder with the backup.' }
if ((Get-Content (Join-Path $backup.FullName 'Programs.txt')).Count -lt 10) { throw 'The list of programs is too short.' }
# Whether there is something for winget depends on the build machine, so the file is replaced by a known one below.
$wingetFile = Join-Path $backup.FullName 'winget.json'
if (Test-Path $wingetFile) {
    Write-Host "winget knows $(((Get-Content $wingetFile -Raw | ConvertFrom-Json).Sources.Packages).Count) programs here."
    Remove-Item $wingetFile
} else { Write-Host 'winget listed no programs here.' }
Click-Button 'Open Back Up for Reinstall'
Click-Button 'Restore...'
Wait-For 'a restore window without anything to restore' { Find-Named 'No drivers, Wi-Fi networks or programs from a backup in *' } | Out-Null
(Wait-For 'cancel button of the restore' $cancel).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
# With something in it, the newest backup is offered. It is not restored: this machine has no Wi-Fi.
New-Item -ItemType Directory (Join-Path $backup.FullName 'Wi-Fi') | Out-Null
Set-Content (Join-Path $backup.FullName 'Wi-Fi\test.xml') '<WLANProfile/>'
Set-Content $wingetFile '{"Sources":[{"SourceDetails":{"Name":"winget"},"Packages":[{"PackageIdentifier":"jqlang.jq"}]}]}'
Click-Button 'Open Back Up for Reinstall'
Click-Button 'Restore...'
Wait-For 'the backup to restore' { Find-Named "Backup: $($backup.FullName)" } | Out-Null
Wait-For 'the programs to restore' {
    Find-Named 'Programs' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
} | Out-Null
# Only Wi-Fi is ticked from the start; installing programs takes long.
Wait-For 'the button to restore' { Find-Named 'Restore (1)' } | Out-Null
Save-Screenshot '27-restore'
(Wait-For 'cancel button of the restore' $cancel).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# An old version of a small program, so there is something to update. Only this one is ticked, the others would take long.
$installer = Invoke-Appx '(Get-AppxPackage Microsoft.DesktopAppInstaller).InstallLocation'
$winget = if ($installer) { Join-Path $installer 'winget.exe' }
if ($winget -and (Test-Path $winget)) {
    & $winget install --id jqlang.jq --exact --version 1.7.1 --silent --accept-package-agreements --accept-source-agreements | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "winget could not install the old version (code $LASTEXITCODE)." }
    $searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('update programs')
    Click-Button 'Open Update Programs'
    $box = Wait-For 'the old program in the list' {
        Find-Named 'jq*' -AlsoOffscreen |
            Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
    } 180
    Save-Screenshot '33-update-programs'
    # With a single update there is no box for all of them.
    $all = Find-Named 'All programs' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
    if ($all) {
        $all = $all.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        # If some were not ticked, the first click ticks them.
        for ($i = 0; $i -lt 2 -and $all.Current.ToggleState -ne 'Off'; $i++) { $all.Toggle(); Start-Sleep -Seconds 1 }
        if ($all.Current.ToggleState -ne 'Off') { throw 'The box for all programs does not untick them.' }
        $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    }
    Click-Button 'Update (1)'
    Click-Button 'Done - Close' -seconds 180
    Wait-For 'the update in the status line' { Find-Named 'Update Programs: updated jq*' } | Out-Null
    $versions = & $winget list --id jqlang.jq --exact --accept-source-agreements | Out-String
    if ($versions -match '1\.7\.1') { throw 'The program still has its old version.' }
    & $winget uninstall --id jqlang.jq --exact --silent --accept-source-agreements | Out-Null
} else { Write-Warning 'This machine has no winget, so updating programs is not checked.' }

# The account window stays open and says what is wrong. Nothing is created here, SystemTests.cs does that.
# Searched for, because its card is below the visible part of the category.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('local account')
Click-Button 'Open Local Account Setup'
function Set-Box([string] $name, [string] $value) {
    $edit = Wait-For "box '$name'" {
        Find-Named $name | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' } | Select-Object -First 1
    }
    $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
Set-Box 'Username' 'not@allowed'
Click-Button 'Create'
Wait-For 'the problem with the name' { Find-Named 'These characters are not allowed*' } | Out-Null
Set-Box 'Username' 'kaspar-ui'
# Typed, because a password box may not take a value from outside.
$password = Wait-For 'password box' {
    Find-Named 'Password' | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' } | Select-Object -First 1
}
$password.SetFocus()
[System.Windows.Forms.SendKeys]::SendWait('one')
Click-Button 'Create'
Wait-For 'the problem with the passwords' { Find-Named 'The two passwords are not the same.' } | Out-Null
Save-Screenshot '22-local-account'
(Wait-For 'cancel button of the account' $cancel).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# The check at sign-in is an entry in the registry. The check itself is further down, when this window is closed.
$checkItem = 'Tell me at sign-in when Windows reverts tweaks'
Click-Button 'Profile'
$toggle = Wait-For 'the check at sign-in in the menu' {
    Find-Named $checkItem | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem' } | Select-Object -First 1
}
Save-Screenshot '38-check-at-sign-in'
$toggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Wait-For 'the check in the status line' { Find-Named 'KASPAR looks at each sign-in*' } | Out-Null
$checkCommand = (Get-ItemProperty "$currentVersion\Run").KASPAR
if ($checkCommand -notlike '"*\KASPAR.exe" --check-reverted') { throw "The entry for the sign-in is wrong: $checkCommand" }
Start-Sleep -Seconds 1 # the menu closes with an animation

# Left on for the command that undoes everything: a pause of updates and another power plan.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('pauses updates')
Select-Update 'Pause for 1 week'
Start-Sleep -Seconds 1
Click-Button 'Apply'
Wait-For 'the second pause in the status line' { Find-Named 'Windows Updates: updates are paused until *' } | Out-Null
function Get-ActivePlan { if ((powercfg.exe /getactivescheme | Out-String) -match '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}') { $Matches[0] } else { throw 'The power plan cannot be read.' } }
$planBefore = Get-ActivePlan
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('power plan manager')
Click-Button 'Open Power Plan Manager'
Click-Button 'Continue'
Click-Button 'Switch'
Wait-For 'the power plan in the status line' { Find-Named 'Power Plan Manager: * is now the active plan.' } | Out-Null
if ((Get-ActivePlan) -eq $planBefore) { throw 'The power plan did not change.' }
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
Start-Sleep -Seconds 1

# Only looked at here. The command line further down turns everything off.
Click-Button 'Profile'
Click-Button 'Undo what KASPAR changed...' 'MenuItem'
Wait-For 'the tweak from before in the list' {
    Find-Named 'Disable Recall Snapshots' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } |
        Select-Object -First 1
} 120 | Out-Null # DISM lists the features first
foreach ($change in 'Windows Updates: Paused until *Not paused', 'Windows Features: Telnet Client *',
    'Sleep & Battery: Timers of programs and tasks (*) *On') {
    Wait-For "'$change' in the list" { Find-Named $change -AlsoOffscreen } | Out-Null
}
Wait-For 'the service that was turned off in the list' { Find-Named 'Background Services: Printing *On' -AlsoOffscreen } | Out-Null
Wait-For 'the startup program that was turned off in the list' { Find-Named "Startup Apps: $startupName *On" -AlsoOffscreen } | Out-Null
Wait-For 'the camera that was turned off in the list' { Find-Named 'App Permissions: Camera for desktop programs *On' -AlsoOffscreen } | Out-Null
Wait-For 'the button that undoes everything' { Find-Named 'Undo (*)' } | Out-Null
Save-Screenshot '29-turn-off-all'
(Wait-For 'cancel button of the list' $cancel).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

# The window must not close in the middle of something. Whether the restore point works does not matter here.
Click-Button 'Restore Point'
Start-Sleep -Milliseconds 200
$process.CloseMainWindow() | Out-Null
Wait-For 'the request to wait' { Find-Named 'Please wait. Stopping now*' } | Out-Null
Save-Screenshot '21-close-while-busy'
Click-Button 'Done - Close' -seconds 90
Start-Sleep -Seconds 1
$process.CloseMainWindow() | Out-Null
if (-not $process.WaitForExit(15000)) { throw 'The window does not close when nothing is running.' }

# The command line, with a tweak that Windows does not have on by itself. Here because only one KASPAR may run at a time.
function Run-Command([string] $arguments, [int] $expected) {
    $file = Join-Path $env:TEMP 'kaspar-output.txt'
    $command = Start-Process $App $arguments -PassThru -RedirectStandardOutput $file
    # Read now, or the exit code is not there after the end.
    $command.Handle | Out-Null
    if (-not $command.WaitForExit(300000)) { $command.Kill(); throw "KASPAR.exe $arguments does not end." }
    $text = Get-Content $file -Raw
    Write-Host "KASPAR.exe $arguments -> $($command.ExitCode)`n$text"
    if ($command.ExitCode -ne $expected) { throw "Expected exit code $expected." }
    $text
}
$commandProfile = Join-Path $env:TEMP 'kaspar-command.json'
'{"format":"kaspar-profile","version":1,"tweaks":["detailedsd"]}' | Set-Content $commandProfile
Run-Command "--apply `"$commandProfile`"" 0 | Out-Null
if ((Run-Command '--list' 0) -notmatch '(?m)^On +detailedsd ') { throw 'The command line did not turn the tweak on.' }
# Turned off behind the back of KASPAR, the way an update of Windows does it.
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'VerboseStatus' 0 -Type DWord
# The check at sign-in says so once, and only opens KASPAR if the user wants it.
$check = Start-Process $App '--check-reverted' -PassThru
$deadline = (Get-Date).AddSeconds(30)
do {
    Start-Sleep -Milliseconds 500
    if ($check.HasExited) { throw 'The check at sign-in found nothing.' }
    $ofCheck = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $check.Id)
    $message = $automation::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $ofCheck)
    $parts = if ($message) { @($message.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition)) } else { @() }
    $no = $parts | Where-Object { $_.Current.AutomationId -eq '7' } | Select-Object -First 1 # IDNO
} until ($no -or (Get-Date) -gt $deadline)
Save-Screenshot '39-message-at-sign-in'
if (-not $no) { throw 'The check at sign-in shows no message.' }
if (-not ($parts | Where-Object { $_.Current.Name -like '*Detailed Shutdown*' })) { throw 'The message does not name the tweak.' }
# UI Automation for .NET cannot press the buttons of a plain message box, so this sends the click itself.
Add-Type -Namespace Native -Name Message -MemberDefinition @'
[DllImport("user32.dll", EntryPoint = "PostMessageW")] public static extern bool Post(System.IntPtr window, uint message, System.IntPtr w, System.IntPtr l);
'@
[Native.Message]::Post([IntPtr] $no.Current.NativeWindowHandle, 0x00F5, 0, 0) | Out-Null # BM_CLICK
if (-not $check.WaitForExit(15000)) { throw 'The check at sign-in keeps running.' }
$check = Start-Process $App '--check-reverted' -PassThru
if (-not $check.WaitForExit(30000)) { $check.Kill(); throw 'The check at sign-in says the same thing twice.' }
Write-Host 'OK: the check at sign-in says once that a tweak was reverted'
if ((Run-Command '--reapply' 0) -notlike '*Detailed Shutdown: turned on again*') { throw 'The command line did not turn the tweak on again.' }
if ((Run-Command '--list' 0) -notmatch '(?m)^On +detailedsd ') { throw 'The tweak is not on again.' }
Run-Command "--revert `"$commandProfile`"" 0 | Out-Null
if ((Run-Command '--list' 0) -notmatch '(?m)^Off +detailedsd ') { throw 'The command line did not turn the tweak off.' }
# The user's own dark mode was not turned on with KASPAR, so it has to stay.
$themes = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
foreach ($name in 'AppsUseLightTheme', 'SystemUsesLightTheme') { Set-ItemProperty $themes $name 0 -Type DWord }
Run-Command "--apply `"$commandProfile`"" 0 | Out-Null
$undone = Run-Command '--revert-all' 0
if ($undone -notlike '*Detailed Shutdown: turned off*') { throw 'The command line did not turn everything off.' }
if ($undone -notlike '*Background Services: Printing: put back*') { throw 'The command line did not put the print service back.' }
foreach ($expected in "Startup Apps: $startupName", "Startup Apps: $taskName", 'App Permissions: Camera for desktop programs') {
    if ($undone -notlike "*${expected}: put back*") { throw "The command line did not put this back: $expected" }
}
if ($undone -like "*Right-Click Menu Items: $menuName*") { throw 'A menu entry that is shown again does not have to be put back.' }
foreach ($expected in 'Windows Updates: Paused until *', 'Power Plan Manager: *', 'Windows Features: Telnet Client', 'Sleep & Battery: Timers of programs and tasks (*)') {
    if ($undone -notlike "*${expected}: put back*") { throw "The command line did not put this back: $expected" }
}
if ((Get-Item $updateSettings).GetValueNames() -like 'Pause*Time') { throw 'Updates are still paused.' }
if ((Get-ActivePlan) -ne $planBefore) { throw 'The power plan is not the one from before.' }
if ((Get-WakeTimers) -ne 1) { throw 'The wake timers are still turned off.' }
if ((Test-Telnet) -ne $telnetBefore) { throw 'The Telnet client is not as before.' }
if ((Get-ScheduledTask $taskName).State -eq 'Disabled') { throw 'The scheduled task is still turned off.' }
$state = (Get-ItemProperty "$currentVersion\Explorer\StartupApproved\Run").$startupName
if ($state[0] -ne 2) { throw "The startup program is still turned off: $state" }
if ((Get-ItemProperty $cameraKeys['desktop programs']).Value -ne 'Allow') { throw 'The camera is still turned off for desktop programs.' }
if ((Get-Service Spooler).StartType -ne $startBefore) { throw 'The print service does not start as before KASPAR.' }
$list = Run-Command '--list' 0
if ($list -notmatch '(?m)^Off +detailedsd ') { throw 'The tweak is still on.' }
if ($list -notmatch '(?m)^On +darkmode ') { throw 'A setting that KASPAR did not change was turned off.' }
if ((Run-Command '--revert-all' 0) -notlike '*Nothing that was changed*') { throw 'There is still something to turn off.' }
Run-Command '--apply no-such-file.json' 2 | Out-Null
