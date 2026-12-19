[CmdletBinding()]
param([string]$Assembly,[string]$PreviewFolder)
$ErrorActionPreference = 'Stop'
if (!$Assembly) { $Assembly = Join-Path $PSScriptRoot '../bin/RelayPane.exe' }
Add-Type -AssemblyName PresentationFramework
$app=New-Object Windows.Application
$exe=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
function Get-RelayType($name) { $exe.GetType("CollaborationChatPreview.$name",$true) }
$root=[IO.Path]::GetTempPath().TrimEnd('\')
$fixture=[IO.Path]::Combine($root,'relaypane-discussion-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
    $storeType=Get-RelayType 'StateStore'
    $winType=Get-RelayType 'ChatWindow'
    $agentType=Get-RelayType 'AgentKind'
    $store=$storeType.GetConstructor(@([string])).Invoke(@($fixture))
    $window=$winType.GetConstructor(@($storeType)).Invoke(@($store))
    $flags=[Reflection.BindingFlags]'Instance,NonPublic'
    function Get-RelayField($name) { $winType.GetField($name,$flags).GetValue($window) }
    function Invoke-RelayMethod($name,[object[]]$a) { $winType.GetMethod($name,$flags).Invoke($window,$a) }
    function Get-Kind($name){ [Enum]::Parse($agentType,$name) }
    $getIcon=(Get-RelayType 'SurfaceMenus').GetMethod('AgentIcon')
    $mark=$null
    foreach($name in 'Codex','PeerCodex'){
        foreach($size in 20,26,28,31) {
            $badge=$getIcon.Invoke($null,@((Get-Kind $name),[double]$size))
            if ($badge.Child -isnot [Windows.Controls.Image] -or $badge.Child.Source.PixelWidth -lt 96 -or !$badge.Child.Source.IsFrozen) {throw 'GPT mark must be ready on first render'}
            if ($mark -and ![Object]::ReferenceEquals($mark,$badge.Child.Source)) {throw 'GPT icon is not cached consistently'}
            $mark=$badge.Child.Source
        }
    }
    $room=Get-RelayField 'workspace'
    $room.ProjectDirectory=$fixture
    $room.Panes[0].Messages.Clear()
    $window.Width=1450
    $window.Height=876
    $window.WindowStartupLocation='Manual'
    $window.Left=-20000; $window.Top=-20000; $window.ShowInTaskbar=$false; $window.ShowActivated=$false
    $window.Show()
    $view=Get-RelayField 'view'
    function Save-View($name){
        $window.UpdateLayout()
        $window.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{})
        $window.UpdateLayout()
        if (!$PreviewFolder) {return}
        $bitmap=New-Object Windows.Media.Imaging.RenderTargetBitmap ([int]$view.ActualWidth),([int]$view.ActualHeight),96,96,([Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($view)
        $encoder=New-Object Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $out=[IO.File]::Create((Join-Path $PreviewFolder $name))
        try{$encoder.Save($out)}finally{$out.Dispose()}
    }
    $views=Get-RelayField 'views'
    $main=$room.Panes[0]
    $hub=$views[$main]
    if (!$main.Hub -or $room.Panes.Count -ne 1 -or !$hub.Composer.IsVisible){throw 'First screen needs a single active composer'}
    $sendList=[Collections.Generic.List[object]]::new()
    $mock=[Action[object]]{param($request) $sendList.Add($request)}
    function Send-Fixture($text) {
        $hub.Composer.Text=$text
        Invoke-RelayMethod 'DispatchDiscussion' @($hub.PSObject.BaseObject,$text,$mock.PSObject.BaseObject)
    }
    function Send-Event($meta) {
        $packet=[Collections.Generic.Dictionary[string,object]]::new()
        $packet['workspace']=$room.Id
        foreach($key in $meta.Keys){$packet[$key]=$meta[$key]}
        Invoke-RelayMethod 'BridgeEvent' @(,$packet.PSObject.BaseObject)
    }
    function Start-Fixture($r) {
        Send-Event @{type='received';agent=$r.agent;run=$r.id}
        Send-Event @{type='start';agent=$r.agent;run=$r.id;group=$r.group;text=$r.text;remaining=0}
        Send-Event @{type='running';agent=$r.agent;run=$r.id}
    }
    function Finish-Fixture($r,$text) {
        Send-Event @{type='finish';agent=$r.agent;run=$r.id;group=$r.group;text=$text;ok=$true;phase='done'}
    }
    Save-View 'discussion-start.png'
    $hub.Composer.Text='@codex@ant'
    $choices=$hub.Container.FindName('Suggestions')
    if ($choices.Children.Count -ne 1) {throw 'Mention prefix did not match'}
    $choices.Children[0].RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.Button]::ClickEvent)))
    if ($hub.Composer.Text -ne '@codex@Antigravity ') {throw 'Mention completion lost the first name'}
    $hub.Composer.Text='@'
    Save-View 'discussion-mention.png'
    Send-Fixture '@Codex@Typo, 请讨论'
    if ($sendList.Count -or $room.Panes.Count -ne 1 -or !$hub.Composer.Text) {throw 'Unknown recipient must fail before dispatch'}
    Send-Fixture '@codex，你是项目负责人。请复核数据处理流程，保留不同意见。'
    if ($room.Lead -ne (Get-Kind Codex) -or $room.Panes.Count -ne 2 -or $sendList.Count -ne 1){throw 'Lead was not selected'}
    $first=$sendList[0]
    Start-Fixture $first
    $room.Panes[1].SessionId='codex-session'
    Finish-Fixture $first '我会先查样本划分和预处理顺序，再对照各方证据。'
    Send-Fixture '@codex@Antigravity，@GPT 你怎么看？请分别核实训练集和测试集是否有重叠。'
    if ($sendList.Count -ne 3 -or $room.Panes.Count -ne 3 -or $sendList[1].group -ne $sendList[2].group -or $sendList[1].id -eq $sendList[2].id) {throw 'Fan-out or de-duplication failed'}
    if($sendList[1].workspace.agents.Count -ne 2 -or $sendList[1].workspace.agents -contains 'None' -or $sendList[2].text -notlike '你怎么看*'){throw 'Wrong recipients or content'}
    if($sendList[1].recipients.Count -ne 2 -or $sendList[1].recipients[1] -ne 'Antigravity'){throw 'Missing parallel audience'}
    Start-Fixture $sendList[1];Start-Fixture $sendList[2]
    $run=$sendList[1].id
    Send-Event @{type='childActivity';agent='Codex';run=$run;child='c1';phase='completed';label='样本核对';task='核对数据来源';detail='按设备编号核对，训练集与测试集无重叠。';action='终端命令 · 完成'}
    Send-Event @{type='childActivity';agent='Codex';run=$run;child='c2';phase='running';label='预处理复核';task='检查归一化参数是否只从训练集计算。';model='Codex'}
    Send-Event @{type='childActivity';agent='Codex';run=$run;child='c2';phase='running';label='预处理复核';action='终端命令 · 进行中'}
    Invoke-RelayMethod 'RenderChildren' @(,$room.Panes[1].PSObject.BaseObject)
    Invoke-RelayMethod 'PlaceSatellites' @()
    Invoke-RelayMethod 'ShowAllPanes' @()
    if ($room.Panes[1].Children.Count -ne 2 -or (Get-RelayField 'satellites').Count -ne 1) { throw 'Child display or deduplication failed' }
    Send-Event @{type='reply';agent='Codex';run=$run;text='已检查设备编号，正在核对归一化步骤。'}
    $other=$sendList[2]
    Finish-Fixture $other '设备编号没有重叠。还需单独确认滑动窗口是否跨越了划分边界。'
    Send-Event @{type='ownerQuestion';id='q';run=$run;agent='Codex';text='@主人 是否把同一设备的不同批次也放在同一组？这会影响划分方法。'}
    Save-View 'discussion-work.png'
    if ($view.FindName('QuestionBanner').Visibility -ne 'Visible') {throw 'No owner prompt'}
    $script:dialogOpened=$false
    $window.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{
        $dialog=Get-RelayField 'questionWindow'
        if ($dialog) {
            $script:dialogOpened=$dialog.IsVisible
            $dialog.Close()
        }
    })|Out-Null
    Invoke-RelayMethod 'AnswerOwner' @()
    if (!$script:dialogOpened -or $view.FindName('QuestionBanner').Visibility -ne 'Visible') {throw 'Defer question failed'}
    Send-Event @{type='ownerClosed';id='q';run=$run;agent='Codex';text='按设备分组。'}
    if ($view.FindName('QuestionBanner').Visibility -ne 'Collapsed') {throw 'Stale owner prompt'}
    Finish-Fixture $sendList[1] '收到，按设备编号划分。'
    $n=$main.Messages.Count
    Send-Event @{type='restored';agent='Codex';run=$run;phase='done';group=$sendList[1].group;text='收到，按设备编号划分。'}
    if ($main.Messages.Count -ne $n){throw 'Duplicate hub result'}
    Send-Fixture '@Antigravity, 你是项目负责人，汇总争议。'
    if ($room.Lead -ne (Get-Kind Antigravity) -or $room.Panes[1].SessionId -ne 'codex-session') {throw 'Lead change broke session'}
    Start-Fixture $sendList[3];Finish-Fixture $sendList[3] '已汇总。'
    Send-Fixture '继续'
    if ($sendList[4].agent -ne 'Antigravity') {throw 'Follow-up misrouted'}
    Start-Fixture $sendList[4]; Finish-Fixture $sendList[4] '已完成。'
    foreach ($name in 'Codex','Dsh','Hermes','ClaudeCode','GeminiCli','OpenCode','QwenCode'){Invoke-RelayMethod 'AddAgent' @((Get-Kind $name))}
    if ($room.Panes.Count -ne 9){throw 'One pane per agent required'}
    Save-View 'discussion-all.png'
    Send-Fixture '@全部，请各自判断'
    if ($sendList.Count -ne 13) {throw 'Expected eight recipients for @all'}
    foreach ($i in 5..12) {Start-Fixture $sendList[$i];Finish-Fixture $sendList[$i] '收到。'}
    if ($main.Messages[-1].Speaker -ne 'Qwen Code') {throw 'Missing author'}
    Invoke-RelayMethod 'RememberWorkspace' @()
    $saved=$store.Load().Conversations | Where-Object Id -eq $room.Id
    if (!$saved.Panes[0].Hub -or $saved.Panes[1].Children.Count -ne 2 -or $saved.Lead -ne (Get-Kind Antigravity)) { throw 'Persistence error' }
    $window.Close()
    'Passed: initial composer, atomic mentions, automatic panes, fan-out, independent replies, owner questions, linked child updates, history and lead switching.'
} finally {
    if($window){$window.Dispatcher.Invoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{})}
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($fixture)) -eq $root) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
