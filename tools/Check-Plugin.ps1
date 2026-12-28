# PowerShell 7. Inspect metadata without running code from the release.
param([string]$Plugin,[string]$Version,[string]$Commit)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Reflection.Metadata
foreach ($file in 'Rlyeh.Localizer.dll','Rlyeh.Localizer.Core.dll') {
    $path = [IO.Path]::Combine($Plugin,$file)
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion
    if (!$Commit -or !$product.EndsWith("+$Commit")) { throw "Unexpected build revision: $file $product" }
    $stream = [IO.File]::OpenRead($path)
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $meta = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $found = 0
        foreach ($handle in $meta.TypeDefinitions) {
            $type = $meta.GetTypeDefinition($handle)
            $name = $meta.GetString($type.Name)
            if ($name -match 'Probe') { throw "Diagnostic type: $name" }
            if ($name -ne 'Plugin') { continue }
            foreach ($id in $type.GetCustomAttributes()) {
                $attr = $meta.GetCustomAttribute($id)
                if ($attr.Constructor.Kind -ne 'MemberReference') { continue }
                $member = $meta.GetMemberReference([System.Reflection.Metadata.MemberReferenceHandle]$attr.Constructor)
                if ($member.Parent.Kind -ne 'TypeReference') { continue }
                $decl = $meta.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$member.Parent)
                if ($meta.GetString($decl.Name) -ne 'BepInPlugin') { continue }
                $blob = $meta.GetBlobBytes($attr.Value)
                $expected = @(1,0)
                foreach ($field in 'local.rlyeh.korean','Rlyeh Korean',$Version) {
                    $expected += $field.Length
                    $expected += [Text.Encoding]::UTF8.GetBytes($field)
                }
                $expected += 0,0
                if (($blob -join ',') -ne ($expected -join ',')) { throw 'Unexpected plugin identity/version' }
                $found++
            }
        }
        if ($file -eq 'Rlyeh.Localizer.dll' -and $found -ne 1) { throw 'Missing plugin attribute' }
        Write-Host "$file $product OK"
    } finally { $pe.Dispose(); $stream.Dispose() }
}
