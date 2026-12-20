param(
    [Parameter(Mandatory = $true)][string]$InstallationDirectory,
    [string]$ApplicationDataDirectory,
    [string]$DaemonWorkingDirectory,
    [string]$InstallationID,
    [string]$UserSid,
    [string]$ResultOutputPath,
    [string]$ResultCodePath,
    [string]$ProcessIDPath,
    [switch]$AllowUnsafeInstallationDirectory,
    [switch]$RepairPathAncestors,
    [switch]$ResetWorkingDirectory,
    [switch]$DeleteDataDirectories
)

$ErrorActionPreference = "Stop"
$reparsePoint = [System.IO.FileAttributes]::ReparsePoint
$trustedIdentities = @(
    "S-1-5-18",
    "S-1-5-32-544",
    "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
)
$dangerousAccess = 0x500D0040

function Write-InstallerOutput([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($ResultOutputPath)) {
        Write-Output $Value
        return
    }
    [System.IO.File]::WriteAllText(
        $ResultOutputPath,
        $Value,
        [System.Text.Encoding]::Unicode
    )
}

function Exit-Installer([int]$Code) {
    if (-not [string]::IsNullOrWhiteSpace($ResultCodePath)) {
        [System.IO.File]::WriteAllText(
            $ResultCodePath,
            [string]$Code,
            [System.Text.Encoding]::ASCII
        )
    }
    exit $Code
}

if (-not [string]::IsNullOrWhiteSpace($ProcessIDPath)) {
    [System.IO.File]::WriteAllText(
        $ProcessIDPath,
        [string]$PID,
        [System.Text.Encoding]::ASCII
    )
}

[void][Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot "InstallerSupport.exe"))

function Get-ExistingPath([string]$TargetPath) {
    $currentPath = [System.IO.Path]::GetFullPath($TargetPath)
    while (-not (Test-Path -LiteralPath $currentPath)) {
        $parentPath = [System.IO.Directory]::GetParent($currentPath)
        if ($null -eq $parentPath) {
            throw "The directory has no existing ancestor."
        }
        $currentPath = $parentPath.FullName
    }
    return $currentPath
}

function Get-AncestorPaths([string]$TargetPath, [string]$VolumeRoot) {
    $paths = [System.Collections.Generic.List[string]]::new()
    $currentPath = Get-ExistingPath ([System.IO.Directory]::GetParent(
        [System.IO.Path]::GetFullPath($TargetPath)
    ).FullName)
    $normalizedVolumeRoot = $VolumeRoot.TrimEnd("\")
    while ($true) {
        [void]$paths.Add($currentPath)
        if ([string]::Equals(
                $currentPath.TrimEnd("\"),
                $normalizedVolumeRoot,
                [System.StringComparison]::OrdinalIgnoreCase
            )) {
            break
        }
        $parentPath = [System.IO.Directory]::GetParent($currentPath)
        if ($null -eq $parentPath -or $parentPath.FullName -eq $currentPath) {
            throw "The directory is outside its resolved volume."
        }
        $currentPath = $parentPath.FullName
    }
    return $paths
}

function Test-PathOverlap([string]$FirstPath, [string]$SecondPath) {
    $first = [System.IO.Path]::GetFullPath($FirstPath).TrimEnd("\")
    $second = [System.IO.Path]::GetFullPath($SecondPath).TrimEnd("\")
    return $first.Equals($second, [System.StringComparison]::OrdinalIgnoreCase) -or
        $first.StartsWith($second + "\", [System.StringComparison]::OrdinalIgnoreCase) -or
        $second.StartsWith($first + "\", [System.StringComparison]::OrdinalIgnoreCase)
}

function Resolve-FixedNTFSVolume([string]$TargetPath, [switch]$Installation) {
    $existingPath = Get-ExistingPath $TargetPath
    $volume = [Box.Installer.InstallationVolume]::ResolveVolumePath($existingPath)
    $driveType = [Box.Installer.InstallationVolume]::ResolveDriveType($volume)
    if ($driveType -ne [Box.Installer.InstallationVolume]::FixedDrive) {
        if ($Installation) {
            Write-InstallerOutput $volume
            Exit-Installer 14
        }
        throw "The directory is not on a fixed local drive: $volume"
    }
    $fileSystem = [Box.Installer.InstallationVolume]::ResolveFileSystemName($volume)
    if (-not [string]::Equals(
            $fileSystem,
            "NTFS",
            [System.StringComparison]::OrdinalIgnoreCase
        )) {
        if ($Installation) {
            Write-InstallerOutput $fileSystem
            Exit-Installer 15
        }
        throw "The directory is not on NTFS: $fileSystem"
    }
    return $volume
}

function Get-RawDirectorySecurity([string]$Path) {
    $security = Get-Acl -LiteralPath $Path
    $binary = $security.GetSecurityDescriptorBinaryForm()
    return [System.Security.AccessControl.RawSecurityDescriptor]::new($binary, 0)
}

function Get-ServiceSid([string]$ServiceName) {
    $serviceNameBytes = [System.Text.Encoding]::Unicode.GetBytes($ServiceName.ToUpperInvariant())
    $hashAlgorithm = [System.Security.Cryptography.SHA1]::Create()
    try {
        $serviceNameHash = $hashAlgorithm.ComputeHash($serviceNameBytes)
    } finally {
        $hashAlgorithm.Dispose()
    }
    $subAuthorities = [System.Collections.Generic.List[uint32]]::new()
    for ($offset = 0; $offset -lt $serviceNameHash.Length; $offset += 4) {
        [void]$subAuthorities.Add([System.BitConverter]::ToUInt32($serviceNameHash, $offset))
    }
    return "S-1-5-80-$($subAuthorities -join '-')"
}

function Test-UnsafePermission($Entry) {
    return $Entry.AceType -eq [System.Security.AccessControl.AceType]::AccessAllowed -and
        ([int]$Entry.AceFlags -band [int][System.Security.AccessControl.AceFlags]::InheritOnly) -eq 0 -and
        $Entry.SecurityIdentifier.Value -notin $trustedIdentities -and
        ($Entry.AccessMask -band $dangerousAccess) -ne 0
}

function Repair-PathPermissions([string[]]$Paths) {
    for ($index = $Paths.Count - 1; $index -ge 0; $index--) {
        $path = $Paths[$index]
        $security = Get-RawDirectorySecurity $path
        $acl = $security.DiscretionaryAcl
        $changed = $false
        for ($i = $acl.Count - 1; $i -ge 0; $i--) {
            $entry = $acl[$i]
            if (([int]$entry.AceFlags -band [int][System.Security.AccessControl.AceFlags]::Inherited) -ne 0 -or
                -not (Test-UnsafePermission $entry)) {
                continue
            }
            if (([int]$entry.AceFlags -band [int][System.Security.AccessControl.AceFlags]::InheritanceFlags) -ne 0) {
                $children = $entry.Copy()
                $children.AceFlags = [int]$entry.AceFlags -bor [int][System.Security.AccessControl.AceFlags]::InheritOnly
                $acl.InsertAce($i + 1, $children)
                $entry.AceFlags = [System.Security.AccessControl.AceFlags]::None
            }
            $entry.AccessMask = $entry.AccessMask -band (-bnot $dangerousAccess)
            if ($entry.AccessMask -eq 0) {
                $acl.RemoveAce($i)
            }
            $changed = $true
        }
        if ($changed) {
            [Box.Installer.DirectoryAccessControl]::SetDirectoryAccess($path, $security)
        }
    }
}

function Assert-PathAncestors([string]$Path, [string]$Volume, [int]$PermissionCode) {
    $paths = @(Get-AncestorPaths $Path $Volume)
    $unsafeAncestor = $null
    foreach ($ancestor in $paths) {
        $item = Get-Item -LiteralPath $ancestor -Force
        if (-not $item.PSIsContainer -or ($item.Attributes -band $reparsePoint)) {
            if ($PermissionCode -eq 13) {
                Write-InstallerOutput $ancestor
                Exit-Installer 11
            }
            throw "Invalid path ancestor: $ancestor"
        }
        if ($AllowUnsafeInstallationDirectory) {
            continue
        }
        $security = Get-RawDirectorySecurity $ancestor
        if ($null -eq $security.Owner -or $security.Owner.Value -notin $trustedIdentities -or
            $null -eq $security.DiscretionaryAcl) {
            if ($PermissionCode -eq 13) {
                Write-InstallerOutput $ancestor
                Exit-Installer 12
            }
            throw "Untrusted path ancestor: $ancestor"
        }
        foreach ($entry in $security.DiscretionaryAcl) {
            if (Test-UnsafePermission $entry) {
                if ($null -eq $unsafeAncestor) { $unsafeAncestor = $ancestor }
                break
            }
        }
    }
    if ($null -eq $unsafeAncestor) { return }
    if (-not $RepairPathAncestors) {
        Write-InstallerOutput $unsafeAncestor
        Exit-Installer $PermissionCode
    }
    Repair-PathPermissions $paths
    foreach ($ancestor in $paths) {
        foreach ($entry in (Get-RawDirectorySecurity $ancestor).DiscretionaryAcl) {
            if (Test-UnsafePermission $entry) {
                Write-InstallerOutput $ancestor
                Exit-Installer 32
            }
        }
    }
}

function Remove-WorkingDirectoryTree([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band $reparsePoint) {
        if ($item.PSIsContainer) {
            [System.IO.Directory]::Delete($item.FullName)
        } else {
            [System.IO.File]::Delete($item.FullName)
        }
        return
    }
    if (-not $item.PSIsContainer) {
        [System.IO.File]::Delete($item.FullName)
        return
    }
    foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) {
        Remove-WorkingDirectoryTree $child.FullName
    }
    [System.IO.Directory]::Delete($item.FullName)
}

function Get-UserApplicationDataPath([string]$UserID) {
    $sid = [System.Security.Principal.SecurityIdentifier]::new($UserID)
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64
    )
    try {
        $profile = $machine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$($sid.Value)")
        if ($null -eq $profile) {
            throw "The Windows user profile is unavailable."
        }
        try {
            $path = $profile.GetValue("ProfileImagePath")
        } finally {
            $profile.Dispose()
        }
    } finally {
        $machine.Dispose()
    }
    if ([string]::IsNullOrWhiteSpace($path)) {
        throw "The Windows user profile is unavailable."
    }
    foreach ($component in @("AppData", "Roaming")) {
        $path = Join-Path $path $component
        if ((Test-Path -LiteralPath $path) -and
            ((Get-Item -LiteralPath $path -Force).Attributes -band $reparsePoint)) {
            throw "The application data directory contains a reparse point: $path"
        }
    }
    return Join-Path $path "sing-box"
}

if ($MyInvocation.InvocationName -eq ".") {
    return
}

try {
    if (-not $AllowUnsafeInstallationDirectory) {
        try {
            $volume = Resolve-FixedNTFSVolume $InstallationDirectory -Installation
        } catch {
            Write-InstallerOutput $_.Exception.Message
            Exit-Installer 16
        }
        if (Test-Path -LiteralPath $InstallationDirectory) {
            $directory = Get-Item -LiteralPath $InstallationDirectory -Force
            if (-not $directory.PSIsContainer -or ($directory.Attributes -band $reparsePoint) -or
                [Box.Installer.DirectoryAccessControl]::ContainsReparsePoint($InstallationDirectory)) {
                Exit-Installer 10
            }
        }
        Assert-PathAncestors $InstallationDirectory $volume 13
    }
    if ([string]::IsNullOrWhiteSpace($DaemonWorkingDirectory)) {
        $commonApplicationData = [Environment]::GetFolderPath(
            [Environment+SpecialFolder]::CommonApplicationData
        )
        $DaemonWorkingDirectory = Join-Path $commonApplicationData "sing-box-daemon"
    }
    $workingDirectory = [System.IO.Path]::GetFullPath($DaemonWorkingDirectory)
    if (Test-PathOverlap $InstallationDirectory $workingDirectory) {
        Write-InstallerOutput $workingDirectory
        Exit-Installer 23
    }
    try {
        Assert-PathAncestors $workingDirectory (Resolve-FixedNTFSVolume $workingDirectory) 17
    } catch {
        Write-InstallerOutput $_.Exception.Message
        Exit-Installer 27
    }

    if (-not [string]::IsNullOrWhiteSpace($ApplicationDataDirectory)) {
        $ApplicationDataDirectory = [System.IO.Path]::GetFullPath($ApplicationDataDirectory)
        if ((Test-PathOverlap $InstallationDirectory $ApplicationDataDirectory) -or
            (Test-PathOverlap $workingDirectory $ApplicationDataDirectory)) {
            Write-InstallerOutput $ApplicationDataDirectory
            Exit-Installer 24
        }
        try {
            Assert-PathAncestors $ApplicationDataDirectory (Resolve-FixedNTFSVolume $ApplicationDataDirectory) 18
            if (Test-Path -LiteralPath $ApplicationDataDirectory) {
                $applicationDataItem = Get-Item -LiteralPath $ApplicationDataDirectory -Force
                if (-not $applicationDataItem.PSIsContainer -or
                    ($applicationDataItem.Attributes -band $reparsePoint)) {
                    throw "The application data directory is invalid."
                }
                if ([Box.Installer.DirectoryAccessControl]::ContainsReparsePoint($ApplicationDataDirectory)) {
                    throw "The application data directory contains a reparse point."
                }
            }
        } catch {
            Write-InstallerOutput $_.Exception.Message
            Exit-Installer 28
        }
    }

    if ($ResetWorkingDirectory) {
        Remove-WorkingDirectoryTree $workingDirectory
        if (Test-Path -LiteralPath $workingDirectory) {
            Exit-Installer 31
        }
        Exit-Installer 0
    }
    if ($DeleteDataDirectories) {
        $applicationPath = $ApplicationDataDirectory
        if (-not [string]::IsNullOrWhiteSpace($applicationPath)) {
            if (Test-Path -LiteralPath $applicationPath) {
                $directoryID = [Box.Installer.DirectoryAccessControl]::ReadDirectoryMarker($applicationPath)
                if ([string]::IsNullOrWhiteSpace($InstallationID) -or $directoryID -ne $InstallationID) {
                    Write-InstallerOutput "The application data directory does not belong to this installation."
                    Exit-Installer 26
                }
            }
        } elseif (-not [string]::IsNullOrWhiteSpace($UserSid)) {
            $applicationPath = Get-UserApplicationDataPath $UserSid
            if ((Test-PathOverlap $InstallationDirectory $applicationPath) -or
                (Test-PathOverlap $workingDirectory $applicationPath)) {
                Write-InstallerOutput $applicationPath
                Exit-Installer 24
            }
        }
        Remove-WorkingDirectoryTree $workingDirectory
        if (Test-Path -LiteralPath $workingDirectory) {
            Exit-Installer 31
        }
        if (-not [string]::IsNullOrWhiteSpace($applicationPath)) {
            Remove-WorkingDirectoryTree $applicationPath
            if (Test-Path -LiteralPath $applicationPath) {
                Exit-Installer 26
            }
        }
        Exit-Installer 0
    }
    if (-not (Test-Path -LiteralPath $workingDirectory)) {
        Exit-Installer 0
    }

    $workingItem = Get-Item -LiteralPath $workingDirectory -Force
    if (-not $workingItem.PSIsContainer -or ($workingItem.Attributes -band $reparsePoint)) {
        Exit-Installer 20
    }
    if ([Box.Installer.DirectoryAccessControl]::ContainsReparsePoint($workingDirectory)) {
        Exit-Installer 20
    }

    $expectedIdentities = @{
        "S-1-5-18" = $false
        "S-1-5-32-544" = $false
    }
    $accessControl = Get-Acl -LiteralPath $workingDirectory
    $owner = $accessControl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if ($owner -ne "S-1-5-18") {
        Exit-Installer 21
    }
    if (-not $accessControl.AreAccessRulesProtected) {
        Exit-Installer 22
    }

    $rules = @($accessControl.GetAccessRules(
        $true,
        $false,
        [System.Security.Principal.SecurityIdentifier]
    ))
    if ($rules.Count -eq 3 -or $rules.Count -eq 4) {
        $expectedIdentities[(Get-ServiceSid "sing-box-daemon")] = $false
    }
    if ($rules.Count -eq 4) {
        $legacyUser = $UserSid
        if ([string]::IsNullOrWhiteSpace($legacyUser) -and
            -not [string]::IsNullOrWhiteSpace($ApplicationDataDirectory) -and
            -not [string]::IsNullOrWhiteSpace($InstallationID) -and
            [System.IO.Directory]::Exists($ApplicationDataDirectory) -and
            [Box.Installer.DirectoryAccessControl]::ReadDirectoryMarker($ApplicationDataDirectory) -eq $InstallationID) {
            $appAcl = Get-Acl -LiteralPath $ApplicationDataDirectory
            if ($appAcl.AreAccessRulesProtected) {
                $legacyUser = $appAcl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
            }
        }
        if ([string]::IsNullOrWhiteSpace($legacyUser) -or
            -not [System.Security.Principal.SecurityIdentifier]::new($legacyUser).IsAccountSid()) {
            Exit-Installer 22
        }
        $expectedIdentities[$legacyUser] = $false
    }
    if ($rules.Count -ne $expectedIdentities.Count) {
        Exit-Installer 22
    }
    foreach ($rule in $rules) {
        if ($rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) {
            Exit-Installer 22
        }
        $identity = $rule.IdentityReference.Value
        if (-not $expectedIdentities.ContainsKey($identity)) {
            Exit-Installer 22
        }
        if ($expectedIdentities[$identity] -or
            [int]$rule.FileSystemRights -ne [int][System.Security.AccessControl.FileSystemRights]::FullControl -or
            $rule.InheritanceFlags -ne (
                [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
                [System.Security.AccessControl.InheritanceFlags]::ObjectInherit
            ) -or
            $rule.PropagationFlags -ne [System.Security.AccessControl.PropagationFlags]::None) {
            Exit-Installer 22
        }
        $expectedIdentities[$identity] = $true
    }
    if ($expectedIdentities.Values -contains $false) {
        Exit-Installer 22
    }
    Exit-Installer 0
} catch {
    $message = "$($_.Exception.Message)$([Environment]::NewLine)$($_.ScriptStackTrace)"
    if ([string]::IsNullOrWhiteSpace($ResultOutputPath)) {
        [Console]::Error.WriteLine($message)
    } else {
        Write-InstallerOutput $message
    }
    Exit-Installer 30
}
