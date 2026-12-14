#requires -version 5.1
param([string]$Version='7.1.0.0',[switch]$Local)
$Variant='Regular'
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
$root=$PSScriptRoot
$env:TEMP=Join-Path $root 'Build\Temp'
$env:TMP=$env:TEMP
New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
if($Version -notmatch '^\d+\.\d+\.\d+\.\d+$'){throw 'Use a four-part version, for example 5.0.1.0.'}
$legacy=Join-Path $root '..\..\InternetV5'
$obfuscar=Join-Path $legacy 'tools\obfuscar\Obfuscar.Console.exe'
if(!$Local -and !(Test-Path -LiteralPath $obfuscar)){throw 'Obfuscar is required for a release build. Use -Local for a local build.'}
if(!$Local){
$private=Join-Path $legacy 'Private'
New-Item -ItemType Directory -Path $private -Force | Out-Null
$acl=New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true,$false)
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow')))
$acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier('S-1-5-18')),'FullControl','ContainerInherit,ObjectInherit','None','Allow')))
[IO.Directory]::SetAccessControl($private,$acl)
$keyFile=Join-Path $private 'update-signing-key.dpapi'
$rsa=New-Object Security.Cryptography.RSACryptoServiceProvider(3072)
$rsa.PersistKeyInCsp=$false
if(Test-Path -LiteralPath $keyFile){
    $clear=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    try{$rsa.FromXmlString([Text.Encoding]::UTF8.GetString($clear))}finally{[Array]::Clear($clear,0,$clear.Length)}
}else{
    $clear=[Text.Encoding]::UTF8.GetBytes($rsa.ToXmlString($true))
    try{[IO.File]::WriteAllBytes($keyFile,[Security.Cryptography.ProtectedData]::Protect($clear,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))}finally{[Array]::Clear($clear,0,$clear.Length)}
}
[IO.File]::WriteAllText((Join-Path $root 'update-public.xml'),$rsa.ToXmlString($false),(New-Object Text.UTF8Encoding($false)))
}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach($variant in @('Regular')){
    $source=Join-Path $root $variant
    $build=Join-Path $root ('Build\'+$variant)
    $release=Join-Path $root ('Release\'+$variant)
    New-Item -ItemType Directory -Path $build,$release -Force | Out-Null
    $name='WorkNetworkApp-V7-'+$variant+'.exe'
    $aes=[Security.Cryptography.Aes]::Create(); $aes.GenerateKey()
    $vault=[IO.File]::ReadAllText((Join-Path $root 'ResourceVault.cs.template')).Replace('@@KEY@@',[Convert]::ToBase64String($aes.Key))
    [IO.File]::WriteAllText((Join-Path $build 'ResourceVault.cs'),$vault)
    $protectedResources=@('WorkProfile.ps1')
    foreach($resource in $protectedResources){
        $aes.GenerateIV(); $data=[IO.File]::ReadAllBytes((Join-Path $source $resource)); $encryptor=$aes.CreateEncryptor()
        try{$cipher=$encryptor.TransformFinalBlock($data,0,$data.Length)}finally{$encryptor.Dispose()}
        [IO.File]::WriteAllBytes((Join-Path $build $resource),[byte[]]($aes.IV+$cipher))
    }
    $aes.Dispose()
    $app=[IO.File]::ReadAllText((Join-Path $source 'InternetApp.cs'))
    $app=$app.Replace('Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkProfile.ps1")','ResourceVault.Open(Assembly.GetExecutingAssembly(), "WorkProfile.ps1")')
    $app=[regex]::Replace($app,'Assembly(File)?Version\("[^\"]+"\)',{param($m) 'Assembly'+$m.Groups[1].Value+'Version("'+$Version+'")'})
    [IO.File]::WriteAllText((Join-Path $build 'InternetApp.cs'),$app,(New-Object Text.UTF8Encoding($true)))
    $args=@('/nologo','/optimize+','/debug-','/target:winexe',('/out:'+(Join-Path $build $name)),('/win32icon:'+(Join-Path $source 'Internet.ico')),('/resource:'+(Join-Path $source 'Internet.ico')+',Internet.ico'),('/resource:'+(Join-Path $source 'Internet-icon.png')+',Internet.png'),('/resource:'+(Join-Path $build 'WorkProfile.ps1')+',WorkProfile.ps1'),'/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Security.dll','/reference:System.DirectoryServices.Protocols.dll',(Join-Path $build 'InternetApp.cs'),(Join-Path $build 'ResourceVault.cs'),(Join-Path $source 'DomainLogin.cs'),(Join-Path $source 'NasShares.cs'),(Join-Path $source 'Dashboard.cs'),(Join-Path $root 'CredentialStore.cs'),(Join-Path $root 'V5Tests.cs'))
    if($variant -eq 'Regular'){$args+=@('/define:REGULAR','/reference:System.Web.Extensions.dll',('/resource:'+(Join-Path $root 'update-public.xml')+',update-public.xml'),(Join-Path $source 'RegularUpdater.cs'))}
    if($Local){$args+=@('/define:LOCAL_BUILD')}
    & $csc @args
    if($LASTEXITCODE -ne 0){throw "$variant compilation failed"}
    if($Local){
        $localFolder=Join-Path $root 'Build\Local'
        New-Item -ItemType Directory -Path $localFolder -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $build $name) -Destination $localFolder -Force
        Write-Host "Built local EXE: $(Join-Path $localFolder $name)"
        return
    }
    $config=Join-Path $build 'obfuscar.xml'
    $xmlEscape={param($s) [Security.SecurityElement]::Escape($s)}
    $inputPath=& $xmlEscape $build; $outputPath=& $xmlEscape $release
    $skip=''
    $modulePath=& $xmlEscape (Join-Path $build $name)
    $xml='<Obfuscator><Var name="InPath" value="'+$inputPath+'"/><Var name="OutPath" value="'+$outputPath+'"/><Var name="KeepPublicApi" value="true"/><Var name="HidePrivateApi" value="true"/><Var name="HideStrings" value="true"/><Var name="RenameProperties" value="false"/><Var name="RenameEvents" value="false"/><Var name="UseUnicodeNames" value="true"/><Module file="'+$modulePath+'">'+$skip+'</Module></Obfuscator>'
    [IO.File]::WriteAllText($config,$xml)
    & $obfuscar $config
    if($LASTEXITCODE -ne 0){throw "$variant obfuscation failed"}
    # Rename maps remain private; they never belong in a distributable folder.
    if(Test-Path (Join-Path $release 'Mapping.txt')){Move-Item -LiteralPath (Join-Path $release 'Mapping.txt') -Destination (Join-Path $build 'Mapping.txt') -Force}
    Write-Host "Built protected $variant EXE: $(Join-Path $release $name)"
}
$regular=Join-Path $root 'Release\Regular'

$exe=Join-Path $regular 'WorkNetworkApp-V7-Regular.exe'
$manifest=[ordered]@{version=$Version;tag=('v'+([version]$Version).ToString(3));sha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant();size=(Get-Item -LiteralPath $exe).Length}
$bytes=[Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
$signature=$rsa.SignData($bytes,'SHA256')
[IO.File]::WriteAllBytes((Join-Path $root 'Build\Regular\update.json'),$bytes)
[IO.File]::WriteAllBytes((Join-Path $root 'Build\Regular\update.sig'),$signature)
$payload=[IO.File]::ReadAllBytes($exe)
$footer=[BitConverter]::GetBytes([int]$bytes.Length)+[BitConverter]::GetBytes([int]$signature.Length)+[Text.Encoding]::ASCII.GetBytes('WI5SIGNEDUPDATE!')
[IO.File]::WriteAllBytes($exe,[byte[]]($payload+$bytes+$signature+$footer))
$rsa.Dispose()
foreach($old in @('update.json','update.sig','SHA256SUMS.txt','README.md')){
    $oldFile=Join-Path $regular $old
    if(Test-Path -LiteralPath $oldFile){Move-Item -LiteralPath $oldFile -Destination (Join-Path $root ('Build\Regular\legacy-'+$old)) -Force}
}
