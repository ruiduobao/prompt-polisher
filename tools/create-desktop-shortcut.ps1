param(
    [string]$TargetExe = (Join-Path $env:LOCALAPPDATA 'PromptPolisher\PromptPolisher.exe')
)
$ErrorActionPreference = 'Stop'
$target = [IO.Path]::GetFullPath($TargetExe)
if (-not (Test-Path -LiteralPath $target -PathType Leaf)) {
    throw 'Executable file does not exist.'
}
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$name = 'AI ' + [char]0x8bdd + [char]0x8bed + [char]0x6da6 + [char]0x8272 + '.lnk'
$linkPath = Join-Path $desktop $name
$shell = New-Object -ComObject WScript.Shell
if (Test-Path -LiteralPath $linkPath) {
    $readLink = Join-Path $env:TEMP (([guid]::NewGuid().ToString()) + '.lnk')
    try {
        Copy-Item -LiteralPath $linkPath -Destination $readLink
        $old = $shell.CreateShortcut($readLink)
        if (-not [string]::Equals($old.TargetPath, $target, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'A different desktop shortcut already uses this name; it was not changed.'
        }
    } finally {
        if (Test-Path -LiteralPath $readLink) { Remove-Item -LiteralPath $readLink }
    }
    Write-Output $linkPath
    return
}
# WScript can fail to save directly to some redirected desktop paths.
$tempLink = Join-Path $env:TEMP (([guid]::NewGuid().ToString()) + '.lnk')
try {
    $link = $shell.CreateShortcut($tempLink)
    $link.TargetPath = $target
    $link.WorkingDirectory = Split-Path -Parent $target
    $link.IconLocation = "$target,0"
    $link.Description = 'AI Prompt Polisher'
    $link.Save()
    Move-Item -LiteralPath $tempLink -Destination $linkPath -ErrorAction Stop
} finally {
    if (Test-Path -LiteralPath $tempLink) { Remove-Item -LiteralPath $tempLink }
}
Write-Output $linkPath
