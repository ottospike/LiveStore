# Assina o LiveStore.exe para a atualização automática (gera LiveStore.exe.sig).
# A chave PRIVADA fica só no PC do autor, em %USERPROFILE%\.livestore\release_key_PRIVADA.xml (nunca no GitHub).
param([string]$Exe = (Join-Path $PSScriptRoot 'LiveStore.exe'))
$key = Join-Path $env:USERPROFILE '.livestore\release_key_PRIVADA.xml'
if (-not (Test-Path $key)) { throw "Chave privada não encontrada em $key" }
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.FromXmlString([IO.File]::ReadAllText($key))
$bytes = [IO.File]::ReadAllBytes($Exe)
$sig = $rsa.SignData($bytes, 'SHA256')
[IO.File]::WriteAllBytes("$Exe.sig", $sig)
Write-Host "Assinado: $Exe.sig ($($sig.Length) bytes)"
