[CmdletBinding()]
param([string]$Assembly, [string]$PreviewImage, [string]$OverviewImage)
$ErrorActionPreference = 'Stop'
if (!$Assembly) { $Assembly = Join-Path $PSScriptRoot '../bin/RelayPane.exe' }
Add-Type -AssemblyName PresentationFramework
$app = New-Object Windows.Application
$exe = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
function TypeOf($name) { $exe.GetType("CollaborationChatPreview.$name", $true) }
$root = [IO.Path]::GetTempPath().TrimEnd('\')
$fixture = [IO.Path]::Combine($root, 'relaypane-layout-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
    $storeType = TypeOf 'StateStore'
    $kind = TypeOf 'AgentKind'
    $winType = TypeOf 'ChatWindow'
    $legacy = '{"ActiveConversationId":"legacy","Conversations":[{"Id":"legacy","Title":"legacy","Panes":[{"Agent":0,"IsMain":true,"Messages":[]}]}]}'
    [IO.File]::WriteAllText((Join-Path $fixture 'history.json'),$legacy)
    $store = $storeType.GetConstructor(@([string])).Invoke(@($fixture))
    $window = $winType.GetConstructor(@($storeType)).Invoke(@($store))
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    function Field($name) { $winType.GetField($name,$flags).GetValue($window) }
    function InvokeWindow($name,[object[]]$arguments) { $winType.GetMethod($name,$flags).Invoke($window,$arguments) }
    function Agent($name) { [Enum]::Parse($kind,$name) }
    function Reflow {
        $window.UpdateLayout()
        $window.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{})
        InvokeWindow 'LayoutPanes' @()
        $window.UpdateLayout()
    }
    $room = Field 'workspace'
    $room.ProjectDirectory = $fixture
    $window.Width=1260; $window.Height=820; $window.WindowStartupLocation='Manual'
    $window.Left=-20000; $window.Top=-20000; $window.ShowInTaskbar=$false; $window.ShowActivated=$false
    $window.Show()
    InvokeWindow 'SelectMainAgent' @((Agent 'Codex'))
    foreach($name in 'Dsh','Antigravity') { InvokeWindow 'AddAgent' @((Agent $name)) }
    Reflow
    $links=Field 'connections'
    (Field 'views')[$room.Panes[0]].SetActivity('处理中','TransferBrush',$null)
    (Field 'views')[$room.Panes[1]].SetActivity('处理中','TransferBrush',$null)
    (Field 'views')[$room.Panes[2]].SetActivity('连接中','TransferBrush',$null)
    $links.Set((Agent 'Dsh'),'sending',(Agent 'Codex'))
    $links.Set((Agent 'Antigravity'),'running',(Agent 'Dsh'))
    $links.Set((Agent 'Antigravity'),'completed',(Agent 'Codex'))
    $entries=$links.GetType().GetField('links',$flags).GetValue($links)
    if($entries.Count -ne 3){throw 'Simultaneous main and peer edges collapsed'}
    $links.Set((Agent 'Dsh'),'running',(Agent 'Antigravity'))
    Reflow
    $method=$links.GetType().GetMethod('BuildTracks',$flags);$method.Invoke($links,@())
    $flows=$links.GetType().GetField('flows',$flags).GetValue($links)
    $pair=$flows | Group-Object { [Runtime.CompilerServices.RuntimeHelpers]::GetHashCode($_.Path) } | Where-Object Count -eq 2 | Select-Object -First 1
    if(!$pair -or $pair.Group[0].Back -eq $pair.Group[1].Back){throw 'Opposite transfers must share geometry and point in opposite directions'}
    $links.Set((Agent 'Dsh'),'completed',(Agent 'Antigravity'))
    # Native details stay in the pane. Store the published tool status, never the transient thinking block.
    $rt=TypeOf 'NativeRow'
    $listType=(TypeOf 'PaneView').GetMethod('SetNativeFeed').GetParameters()[0].ParameterType
    $feed=[Activator]::CreateInstance($listType)
    foreach ($vals in @(@('thought','思考','正在比对两次模拟写入的结果。',''),@('tool','读取文件','核对项目目录与相邻目录。','完成'))) {
        $row=[Activator]::CreateInstance($rt);$row.Kind=$vals[0];$row.Label=$vals[1];$row.Text=$vals[2];$row.Status=$vals[3]
        $feed.Add($row)
    }
    $worker=(Field 'views')[$room.Panes[1]]
    $worker.SetNativeFeed($feed)
    $exp=$worker.GetType().GetField('liveDetails',$flags).GetValue($worker)
    $exp.IsExpanded=$true
    if($exp.Content.Text -notlike '*模拟写入*'){throw 'Native details are not inspectable'}
    $worker.FinishStream('', $false, $null)
    if(!$room.Panes[1].Messages[-1].NativeActivity -or $room.Panes[1].Messages[-1].Text -like '*模拟写入*'){throw 'Native history policy failed'}
    $exp.IsExpanded=$false
    if($PreviewImage) {
        $views=Field 'views'
        $messageType=TypeOf 'ChatMessage'
        foreach ($example in @(
            @(0,'你','请核对工作目录的文件权限。'),
            @(0,'Codex → DSH','请检查写入范围，再请 Antigravity 复核结果。'),
            @(1,'Codex → DSH','检查工作目录的写入范围。'),
            @(1,'DSH → Antigravity','请复核目录外的写入结果。'),
            @(2,'DSH → Antigravity','请复核目录外的写入结果。')
        )) {
            $m=[Activator]::CreateInstance($messageType)
            $m.Speaker=[string]$example[1]; $m.Text=[string]$example[2]
            $m.FromUser=$example[0] -eq 0; $m.CreatedAt=[datetime]::UtcNow
            $views[$room.Panes[$example[0]]].AddMessage($m)
        }
        Reflow
        $grid=Field 'view'
        $bitmap=New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]$grid.ActualWidth),([int]$grid.ActualHeight),96,96,([Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($grid)
        $png=New-Object Windows.Media.Imaging.PngBitmapEncoder
        $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream=[IO.File]::Create($PreviewImage);try{$png.Save($stream)}finally{$stream.Dispose()}
    }
    foreach($pane in $room.Panes) {
        $rect = (Field 'placement').Bounds[$pane]
        $grip = (Field 'views')[$pane].Container.FindName('PaneResize')
        $start = New-Object Windows.Controls.Primitives.DragStartedEventArgs 2,2
        $start.RoutedEvent = [Windows.Controls.Primitives.Thumb]::DragStartedEvent
        $grip.RaiseEvent($start)
        $move = New-Object Windows.Controls.Primitives.DragDeltaEventArgs 65,33
        $move.RoutedEvent = [Windows.Controls.Primitives.Thumb]::DragDeltaEvent
        $grip.RaiseEvent($move)
        $end = New-Object Windows.Controls.Primitives.DragCompletedEventArgs 65,33,$false
        $end.RoutedEvent = [Windows.Controls.Primitives.Thumb]::DragCompletedEvent
        $grip.RaiseEvent($end)
        Reflow
        if ([Math]::Abs($pane.Width-$rect.Width-65) -gt 1 -or [Math]::Abs($pane.Height-$rect.Height-33) -gt 1){throw 'Resize gesture did not reach the dock layout'}
    }
    foreach($name in 'Codex','Hermes','ClaudeCode','GeminiCli','OpenCode','QwenCode') { InvokeWindow 'AddAgent' @((Agent $name)) }
    if ($room.Panes.Count -ne 9) { throw 'All eight workers must be selectable' }
    if($OverviewImage) {
        InvokeWindow 'ShowAllPanes' @()
        Reflow
        $grid=Field 'view'
        $image=New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]$grid.ActualWidth),([int]$grid.ActualHeight),96,96,([Windows.Media.PixelFormats]::Pbgra32)
        $image.Render($grid);$encoder=New-Object Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
        $output=[IO.File]::Create($OverviewImage);try{$encoder.Save($output)}finally{$output.Dispose()}
    }
    $main=$room.Panes[0]; $main.Width=680; $main.Height=440
    $room.Panes[1].Width=341; $room.Panes[1].Height=305
    $room.Panes[2].Placement='Top';$room.Panes[3].Placement='Bottom'
    foreach ($width in 1260,650) {
        $window.Width=$width; Reflow
        $layout=Field 'placement'; $links=Field 'connections'; $router=$links.GetType().GetField('router',$flags).GetValue($links)
        $views=Field 'views'
        foreach($pane in $room.Panes) {
            if($null -eq $views[$pane].Container.FindName('PaneResize')){throw 'Missing resize grip'}
            foreach($target in $room.Panes) {
                if($pane -eq $target){continue}
                if($layout.Bounds[$pane].IntersectsWith($layout.Bounds[$target])){throw 'Overlapping panes'}
                $path=$router.Route($pane.Agent,$target.Agent)
                if(!$path){throw "Missing route $($pane.Agent) -> $($target.Agent)"}
                for($sample=0;$sample -le 20;$sample++){
                    $at=New-Object Windows.Point; $tangent=New-Object Windows.Point
                    $path.GetPointAtFractionLength($sample/20,[ref]$at,[ref]$tangent)
                    foreach($card in $layout.Bounds.Values){if($card.Contains($at)){throw 'Route enters a pane'}}
                }
            }
        }
        if($layout.Bounds[$main].Width -ne 680 -or $layout.Bounds[$room.Panes[1]].Height -ne 305){throw 'Resize lost'}
    }
    $window.Width=1260;Reflow
    InvokeWindow 'ShowAllPanes' @()
    $camera=Field 'camera';$pointer=[Windows.Point]::new(182,209)
    $initial=$camera.Inverse.Transform($pointer)
    InvokeWindow 'ZoomAt' @($pointer.PSObject.BaseObject,[double]1.45)
    $after=$camera.Inverse.Transform($pointer)
    if(($after-$initial).Length -gt .001){throw 'Wheel zoom moved the world point beneath the cursor'}
    $prev=$camera.Transform($initial);$shift=[Windows.Vector]::new(267,-123)
    InvokeWindow 'PanBy' @(,$shift.PSObject.BaseObject)
    if((($camera.Transform($initial)-$prev)-$shift).Length -gt .001){throw 'Pan displacement wrong'}
    $scene=Field 'placement';$router=$links.GetType().GetField('router',$flags).GetValue($links)
    $window.Opacity=0
    $grab=(Field 'views')[$main].Container.FindName('PaneResize')
    [Windows.Input.Mouse]::Capture($grab) | Out-Null
    $watch=[Diagnostics.Stopwatch]::StartNew()
    for($i=0;$i -lt 5;$i++){
        foreach($stateName in 'Maximized','Minimized','Normal'){
            $window.WindowState=$stateName
            $window.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{})
            if([Windows.Input.Mouse]::Captured){throw 'Mouse capture survived a window transition'}
        }
    }
    $watch.Stop()
    if(![object]::ReferenceEquals($scene,(Field 'placement')) -or
        ![object]::ReferenceEquals($router,$links.GetType().GetField('router',$flags).GetValue($links))){throw 'Window transition rebuilt world geometry'}
    "15 native window state changes: $($watch.ElapsedMilliseconds) ms, no scene rebuild."
    foreach ($pane in @($main,$room.Panes[1])) {
        $menu=New-Object Windows.Controls.ContextMenu
        InvokeWindow 'AddFilePolicyMenu' @($menu.PSObject.BaseObject,$pane.PSObject.BaseObject)
        $choice=$menu.Items[0].Items | Where-Object { $_.Header -like '*工作目录可写' } | Select-Object -First 1
        if(!$choice){throw 'Missing per-pane workspace permission'}
        $choice.RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.MenuItem]::ClickEvent)))
        if($pane.FilePolicy -ne 'workspace-write'){throw 'Permission selection failed'}
    }
    $reviewMenu=New-Object Windows.Controls.ContextMenu
    InvokeWindow 'AddCollaborationMenu' @(,$reviewMenu.PSObject.BaseObject)
    if ($reviewMenu.Items.Count -ne 2 -or $reviewMenu.Items[1].Items.Count -ne 5) {throw 'Missing task overview or limits'}
    $reviewMenu.Items[1].Items[1].RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.MenuItem]::ClickEvent)))
    if ($room.DelegationLimit -ne 3) {throw 'Delegation limit not applied'}
    $exchange=[Activator]::CreateInstance((TypeOf 'CollaborationExchange'))
    $exchange.Id='1234567890'; $exchange.Source=Agent 'Codex'; $exchange.Target=Agent 'Dsh'
    $exchange.Status='completed'; $exchange.Delivery='queued'; $exchange.FinishedAt=[DateTime]::UtcNow
    $room.Exchanges.Add($exchange)
    if ((InvokeWindow 'CollaborationSummary' @()) -notmatch '12345678') {throw 'Missing stable task identifier'}
    InvokeWindow 'RememberWorkspace' @()
    $saved=$store.Load().Conversations | Where-Object Id -eq $room.Id
    if ($saved.DelegationLimit -ne 3 -or $saved.Exchanges[-1].Delivery -ne 'queued' -or !$saved.Exchanges[-1].FinishedAt) {throw 'Collaboration settings lost on reload'}
    'Task overview, receipt status and delegation limit persisted.'
    if([Math]::Abs($saved.CanvasZoom-1.45) -gt .001 -or [Math]::Abs($saved.CanvasX-$room.CanvasX) -gt .001){throw 'Camera state not saved'}
    if($saved.Panes[0].Width -ne 680 -or $saved.Panes[1].Height -ne 305 -or $saved.Panes[0].FilePolicy -ne 'workspace-write'){throw 'Pane state lost on reload'}
    'WPF layout passed: nine panes, real resize handlers, wide and narrow viewports, 144 directed routes, independent sizes and saved permissions.'
} finally {
    if ($window) { $window.Close() }
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($fixture)) -eq $root) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
