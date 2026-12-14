param([ValidateSet('connect','restore','disconnect-sari','internet-on','internet-off','internet-detect')][string]$Operation,
      [string]$ProfileDomain = 'SAD.UM.AC.IR', [string]$Dns = '', [string]$AdapterIds = '')
$ErrorActionPreference = 'Stop'
$directory = Join-Path $env:ProgramData 'WorkInternetV3'
$stateFile = Join-Path $directory 'dns-backup.xml'
$globalFile = Join-Path $directory 'global-dns-backup.xml'
$disabledFile = Join-Path $directory 'disabled-work-adapters.xml'
$profileFile = Join-Path $directory 'sari-domain.txt'
$tcpip = 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters'
function Get-WiredAdapters {
    Get-NetAdapter -Physical | Where-Object {
        $_.PhysicalMediaType -ne 'Native 802.11' -and $_.InterfaceDescription -notmatch 'Wi-Fi|Wireless|Bluetooth'
    }
}
if ($Operation -eq 'internet-detect') {
    $profiles = @(Get-NetConnectionProfile | Where-Object {
        $_.NetworkCategory -eq 'DomainAuthenticated' -and $_.Name.TrimEnd('.') -eq $ProfileDomain
    })
    $ids = @((Get-WiredAdapters) | Where-Object {
        $_.Status -eq 'Up' -and $_.ifIndex -in $profiles.InterfaceIndex
    } | ForEach-Object { ([guid]$_.InterfaceGuid).ToString() })
    $ids -join ','
    return
}
if ($Operation -in 'internet-on','internet-off') {
    $internetFile = Join-Path $directory 'disabled-internet-adapters.xml'
    $savedIds = if (Test-Path -LiteralPath $internetFile) { @((Import-Clixml -LiteralPath $internetFile) | ForEach-Object { [string]$_ }) } else { @() }
    $savedIds = @($savedIds)
    $wired = @(Get-WiredAdapters)
    if ($Operation -eq 'internet-off') {
        $allowed = @($AdapterIds -split ',' | Where-Object { $_ } | ForEach-Object { ([guid]$_).ToString() })
        $active = @($wired | Where-Object { $_.Status -eq 'Up' -and ([guid]$_.InterfaceGuid).ToString() -in $allowed })
        if ($active.Count -eq 0) { throw 'You are not connected to Ferdowsi over the verified Ethernet connection.' }
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $savedIds = @($savedIds + @($active | ForEach-Object { [string]$_.InterfaceGuid }) | Select-Object -Unique)
        Export-Clixml -InputObject $savedIds -LiteralPath $internetFile
        foreach ($nic in $active) { Disable-NetAdapter -InputObject $nic -Confirm:$false }
        Write-Output 'Wired Ethernet disconnected.'
    } else {
        foreach ($nic in $wired) {
            if ([string]$nic.InterfaceGuid -notin $savedIds) { continue }
            if ($nic.Status -eq 'Disabled') { Enable-NetAdapter -InputObject $nic -Confirm:$false }
            $savedIds = @($savedIds | Where-Object { $_ -ne [string]$nic.InterfaceGuid })
            Export-Clixml -InputObject $savedIds -LiteralPath $internetFile
        }
        if ($savedIds.Count -eq 0 -and (Test-Path -LiteralPath $internetFile)) { Remove-Item -LiteralPath $internetFile }
        for ($attempt = 0; $attempt -lt 15; $attempt++) {
            $active = @(Get-WiredAdapters | Where-Object Status -eq 'Up')
            if ($active.Count -gt 0) {
                ($active | ForEach-Object { ([guid]$_.InterfaceGuid).ToString() }) -join ','
                return
            }
            Start-Sleep -Seconds 1
        }
        throw 'No active wired Ethernet adapter found. Check the cable and retry.'
    }
    return
}
$disabled = if (Test-Path -LiteralPath $disabledFile) { @((Import-Clixml -LiteralPath $disabledFile) | ForEach-Object { [string]$_ }) } else { @() }
$disabled = @($disabled)
if ($Operation -eq 'connect' -or $Operation -eq 'restore') {
    if ($disabled.Count -gt 0) {
        $available = @(Get-NetAdapter -IncludeHidden)
        foreach ($guid in $disabled) {
            $nic = $available | Where-Object { [string]$_.InterfaceGuid -eq $guid } | Select-Object -First 1
            if ($null -eq $nic) { continue }
            if ($nic.Status -eq 'Disabled') { Enable-NetAdapter -InputObject $nic -Confirm:$false }
            $disabled = @($disabled | Where-Object { $_ -ne $guid })
            Export-Clixml -InputObject $disabled -LiteralPath $disabledFile
        }
        if ($disabled.Count -eq 0) { Remove-Item -LiteralPath $disabledFile }
        for ($attempt = 0; $Operation -eq 'connect' -and $attempt -lt 10; $attempt++) {
            if (!(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.PhysicalMediaType -ne 'Native 802.11' -and $_.InterfaceDescription -notmatch 'Wi-Fi|Wireless|Bluetooth' })) { Start-Sleep -Seconds 1 } else { break }
        }
    }
}
if ($Operation -eq 'connect') {
    $adapters = @(Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.PhysicalMediaType -ne 'Native 802.11' -and $_.InterfaceDescription -notmatch 'Wi-Fi|Wireless|Bluetooth' })
    if ($adapters.Count -eq 0) { throw 'No connected physical Ethernet adapter found. Connect your work Ethernet cable and retry. Wi-Fi internet can still be checked with Check connection.' }
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    if (!(Test-Path -LiteralPath $globalFile)) {
        $registry = Get-ItemProperty -LiteralPath $tcpip
        [pscustomobject]@{
            Domain = [string]$registry.Domain; NVDomain = [string]$registry.'NV Domain'
            HadDomain = ($null -ne $registry.PSObject.Properties['Domain']); HadNVDomain = ($null -ne $registry.PSObject.Properties['NV Domain'])
            HadSync = ($null -ne $registry.PSObject.Properties['SyncDomainWithMembership']); Sync = $registry.SyncDomainWithMembership
            Suffixes = @((Get-DnsClientGlobalSetting).SuffixSearchList)
            HadSearch = ($null -ne $registry.PSObject.Properties['SearchList']); Search = [string]$registry.SearchList
        } | Export-Clixml -LiteralPath $globalFile
    }
    $state = if (Test-Path -LiteralPath $stateFile) { Import-Clixml -LiteralPath $stateFile } else { @() }
    foreach ($adapter in $adapters) {
        if (@($state | Where-Object { $_.Guid -eq [string]$adapter.InterfaceGuid }).Count -eq 0) {
            $client = Get-DnsClient -InterfaceIndex $adapter.ifIndex
            $interfaceKey = Join-Path $tcpip ('Interfaces\' + ([guid]$adapter.InterfaceGuid).ToString('B'))
            $staticDns = (Get-ItemProperty -LiteralPath $interfaceKey -ErrorAction SilentlyContinue).NameServer
            $state = @($state) + [pscustomobject]@{ Guid = [string]$adapter.InterfaceGuid; Name = $adapter.Name; Suffix = [string]$client.ConnectionSpecificSuffix; StaticDns = [string]$staticDns; DnsChanged = $false }
        }
    }
    if ($Dns) {
        foreach ($saved in $state) {
            if ($saved.Guid -notin @($adapters | ForEach-Object { [string]$_.InterfaceGuid })) { continue }
            if (!$saved.PSObject.Properties['DnsChanged']) {
                $interfaceKey = Join-Path $tcpip ('Interfaces\' + ([guid]$saved.Guid).ToString('B'))
                $staticDns = (Get-ItemProperty -LiteralPath $interfaceKey -ErrorAction SilentlyContinue).NameServer
                $saved | Add-Member -NotePropertyName StaticDns -NotePropertyValue ([string]$staticDns)
                $saved | Add-Member -NotePropertyName DnsChanged -NotePropertyValue $false
            }
            $saved.DnsChanged = $true
            $saved | Add-Member -NotePropertyName AppliedDns -NotePropertyValue $Dns -Force
        }
    }
    $state | Export-Clixml -LiteralPath $stateFile
    Set-Content -LiteralPath $profileFile -Value $ProfileDomain -Encoding UTF8
    Set-ItemProperty -LiteralPath $tcpip -Name 'Domain' -Value $ProfileDomain
    Set-ItemProperty -LiteralPath $tcpip -Name 'NV Domain' -Value $ProfileDomain
    Set-ItemProperty -LiteralPath $tcpip -Name 'SyncDomainWithMembership' -Value 0 -Type DWord
    Set-DnsClientGlobalSetting -SuffixSearchList @($ProfileDomain)
    foreach ($adapter in $adapters) {
        Set-DnsClient -InterfaceIndex $adapter.ifIndex -ConnectionSpecificSuffix $ProfileDomain
        if ($Dns) { Get-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 | Set-DnsClientServerAddress -ServerAddresses ($Dns -split ',') }
        Write-Output ('Work DNS suffix applied to ' + $adapter.Name + '.')
    }
    Clear-DnsClientCache
    Write-Output 'SARI DNS setup complete.'
} else {
    $activeDomain = if (Test-Path -LiteralPath $profileFile) { (Get-Content -LiteralPath $profileFile -Raw).Trim() } else { 'SAD.UM.AC.IR' }
    if (Test-Path -LiteralPath $globalFile) {
        $globalState = Import-Clixml -LiteralPath $globalFile
        if ($Operation -eq 'disconnect-sari') {
            if ($globalState.Domain -eq $activeDomain) { $globalState.Domain = '' }
            if ($globalState.NVDomain -eq $activeDomain) { $globalState.NVDomain = '' }
            $globalState.Suffixes = @($globalState.Suffixes | Where-Object { $_ -ne $activeDomain })
            $globalState.Search = (($globalState.Search -split ',') | Where-Object { $_.Trim() -ne $activeDomain }) -join ','
        }
        if ($globalState.HadDomain) { Set-ItemProperty -LiteralPath $tcpip -Name 'Domain' -Value $globalState.Domain } else { Remove-ItemProperty -LiteralPath $tcpip -Name 'Domain' -ErrorAction SilentlyContinue }
        if ($globalState.HadNVDomain) { Set-ItemProperty -LiteralPath $tcpip -Name 'NV Domain' -Value $globalState.NVDomain } else { Remove-ItemProperty -LiteralPath $tcpip -Name 'NV Domain' -ErrorAction SilentlyContinue }
        if ($globalState.HadSync) { Set-ItemProperty -LiteralPath $tcpip -Name 'SyncDomainWithMembership' -Value ([int]$globalState.Sync) -Type DWord } else { Remove-ItemProperty -LiteralPath $tcpip -Name 'SyncDomainWithMembership' -ErrorAction SilentlyContinue }
        if (@($globalState.Suffixes).Count -gt 0) { Set-DnsClientGlobalSetting -SuffixSearchList @($globalState.Suffixes) }
        if ($globalState.HadSearch) { Set-ItemProperty -LiteralPath $tcpip -Name 'SearchList' -Value $globalState.Search } else { Remove-ItemProperty -LiteralPath $tcpip -Name 'SearchList' -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $globalFile -Force
        Write-Output 'Original system DNS suffix settings restored.'
    }
    $state = if (Test-Path -LiteralPath $stateFile) { @(Import-Clixml -LiteralPath $stateFile) } else { @() }
    $missing = @()
    $adapters = @(Get-NetAdapter -IncludeHidden)
    foreach ($saved in $state) {
        $adapter = $adapters | Where-Object { [string]$_.InterfaceGuid -eq $saved.Guid } | Select-Object -First 1
        if ($null -eq $adapter) { $missing += $saved; Write-Output ('Adapter unavailable: ' + $saved.Name + '. Backup kept for retry.'); continue }
        $suffix = [string]$saved.Suffix
        if ($Operation -eq 'disconnect-sari' -and $suffix -eq $activeDomain) { $suffix = '' }
        Set-DnsClient -InterfaceIndex $adapter.ifIndex -ConnectionSpecificSuffix $suffix
        if ($saved.DnsChanged) {
            $dnsClient = Get-DnsClientServerAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4
            $original = @($saved.StaticDns -split '[,\s]+' | Where-Object { $_ })
            if ($Operation -eq 'disconnect-sari') { $original = @($original | Where-Object { $_ -notin ($saved.AppliedDns -split ',') }) }
            if ($original.Count) { $dnsClient | Set-DnsClientServerAddress -ServerAddresses $original }
            else { $dnsClient | Set-DnsClientServerAddress -ResetServerAddresses }
        }
        Write-Output ('Original DNS suffix restored for ' + $adapter.Name + '.')
    }
    Clear-DnsClientCache
    if ($missing.Count -gt 0) { $missing | Export-Clixml -LiteralPath $stateFile; throw 'Some adapters are unavailable. Reconnect them and restore again.' }
    if (Test-Path -LiteralPath $stateFile) { Remove-Item -LiteralPath $stateFile -Force }
    if (Test-Path -LiteralPath $profileFile) { Remove-Item -LiteralPath $profileFile -Force }
    Write-Output 'SARI DNS restore complete.'
}
