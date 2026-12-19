[CmdletBinding()]
param([string]$Assembly)
if (!$Assembly) { $Assembly = Join-Path $PSScriptRoot '../bin/RelayPane.exe' }

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$stage = [IO.Path]::GetFullPath((Join-Path $root ('relaypane-history-' + [Guid]::NewGuid().ToString('N'))))
if ([IO.Path]::GetDirectoryName($stage) -ne $root) { throw 'Invalid fixture path' }
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    $exe = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
    $type = $exe.GetType('CollaborationChatPreview.StateStore', $true)
    $store = [Activator]::CreateInstance($type, [object[]]@($stage))
    $path = Join-Path $stage 'history.json'
    $fixture = '{"Theme":0,"ActiveConversationId":"legacy","Conversations":[{"Id":"legacy","Title":"legacy","UpdatedAt":"/Date(1000)/","Panes":[{"Agent":1,"IsMain":true,"SessionId":"original","Messages":[{"Text":"existing","CreatedAt":"/Date(1000)/","FromUser":true}]},{"Agent":1,"IsClosed":true,"Messages":[]},{"Agent":1,"SeparatePeer":true,"SessionId":"worker","Directory":"D:\\workers","DeliveredRuns":["run/done"],"Outbox":[{"Id":"safe-id","Text":"queued"}],"Messages":[]}]}]}'
    [IO.File]::WriteAllText($path,$fixture)
    foreach ($pass in 1..2) { $store.Save($store.Load()) }
    $saved = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    $panes = @($saved.Conversations[0].Panes)
    if ($panes.Count -ne 2 -or $panes[0].SessionId -ne 'original' -or $panes[0].Messages[0].Text -ne 'existing' -or
        $panes[1].SessionId -ne 'worker' -or !$panes[1].SeparatePeer -or $panes[1].Directory -ne 'D:\workers' -or
        $panes[1].Outbox[0].Id -ne 'safe-id' -or $panes[1].DeliveredRuns[0] -ne 'run/done' -or !(Test-Path "$path.bak")) {
        throw 'History migration or round trip changed the fixture'
    }
    $before=(Get-FileHash -LiteralPath $path).Hash
    $newStore=$type.GetConstructor(@([string],[string],[bool])).Invoke(@($stage,$null,$true))
    $copy=$newStore.Load()
    if($copy.ActiveConversationId -or $copy.Conversations.Count -ne 1){throw 'Migration should open a fresh composer'}
    $copy.Conversations[0].Title='new copy'
    $newStore.Save($copy)
    if((Get-FileHash -LiteralPath $path).Hash -ne $before -or $newStore.Load().Conversations[0].Title -ne 'new copy'){throw 'History version isolation failed'}
    'History round trip passed: old bindings, same-provider worker, queued input, result receipts, atomic backup and version isolation.'
} finally {
    if (([IO.DirectoryInfo]$stage).Parent.FullName.TrimEnd('\') -eq $root) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
