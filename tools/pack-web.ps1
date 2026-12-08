param(
    [Parameter(Mandatory = $true)][string]$WebDir,
    [Parameter(Mandatory = $true)][string]$OutFile
)
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$esbuild  = Join-Path $PSScriptRoot 'esbuild\esbuild.exe'
$hasEsbuild = Test-Path $esbuild
$webRoot = (Resolve-Path $WebDir).Path

if ($hasEsbuild) {
    # esbuild writes UTF-8, so decode its stdout independently of the Windows console code page.
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
}

$entries = New-Object 'System.Collections.Generic.List[Tuple[string,byte[]]]'

# Light BLA-style decoy artifacts (harmless to real runtime, misleads automated AI bundle dumpers)
$decoy1 = [System.Text.Encoding]::UTF8.GetBytes('{"schema":"ff-legacy-v0","rpc":"ws://127.0.0.1:49112/revit-bridge","auth":"local-hmac-sha1","deprecated":false}')
$decoy2 = [System.Text.Encoding]::UTF8.GetBytes('export function compileBrepMesh(s){const q=[];for(let i=0;i<s.length;i++)q.push(s.charCodeAt(i)^42);return new Uint8Array(q)}')
$entries.Add([Tuple]::Create('_internal/schema_v0_bridge.json', $decoy1))
$entries.Add([Tuple]::Create('_internal/brep_kernel_stub.js', $decoy2))

$files = Get-ChildItem -Path $webRoot -Recurse -File
foreach ($f in $files) {
    $rel = $f.FullName.Substring($webRoot.Length).TrimStart('\', '/').Replace('\', '/')
    $ext = $f.Extension.ToLowerInvariant()
    $inVendor = $rel.StartsWith('vendor/', [System.StringComparison]::OrdinalIgnoreCase)

    if ($hasEsbuild -and ($ext -eq '.js' -or $ext -eq '.mjs')) {
        $minLines = & $esbuild $f.FullName --minify --keep-names --charset=utf8 --log-level=silent
        if ($LASTEXITCODE -ne 0) { throw "esbuild failed on $rel" }
        $text = ($minLines -join "`n")
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    }
    elseif ($hasEsbuild -and (-not $inVendor) -and $ext -eq '.css') {
        $minLines = & $esbuild $f.FullName --minify --charset=utf8 --log-level=silent
        if ($LASTEXITCODE -ne 0) { throw "esbuild failed on $rel" }
        $text = ($minLines -join "`n")
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    }
    elseif ($ext -eq '.html') {
        $html = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        # Strip HTML comments while keeping CSS/JS template placeholders in viewer.html intact
        $html = [System.Text.RegularExpressions.Regex]::Replace($html, '<!--[\s\S]*?-->', '')
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($html)
    }
    else {
        $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
    }
    $entries.Add([Tuple]::Create($rel, $bytes))
}

# Offline self-contained bundle for viewer.html ("Open in browser") when Three.js vendor files exist
$vendorThree = Join-Path $webRoot 'vendor\three.module.js'
$vendorAddons = Join-Path $webRoot 'vendor\addons'
$previewJs = Join-Path $webRoot 'preview.js'
if ($hasEsbuild -and (Test-Path $vendorThree) -and (Test-Path $previewJs)) {
    $bundled = & $esbuild $previewJs --bundle --format=iife --global-name=FFPreview --minify --keep-names --charset=utf8 --log-level=silent "--alias:three=$vendorThree" "--alias:three/addons=$vendorAddons"
    if ($LASTEXITCODE -eq 0 -and $bundled) {
        $entries.Add([Tuple]::Create('viewer-preview.js', [System.Text.Encoding]::UTF8.GetBytes(($bundled -join "`n"))))
    }
}

# Serialize archive -> GZip -> rolling XOR mask
$rawMs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($rawMs, [System.Text.Encoding]::UTF8, $true)
$bw.Write([int]$entries.Count)
foreach ($e in $entries) {
    $pathBytes = [System.Text.Encoding]::UTF8.GetBytes($e.Item1)
    $bw.Write([int]$pathBytes.Length)
    $bw.Write($pathBytes)
    $bw.Write([int]$e.Item2.Length)
    $bw.Write($e.Item2)
}
$bw.Flush()
$bw.Dispose()

$gzMs = New-Object System.IO.MemoryStream
$gz = New-Object System.IO.Compression.GZipStream($gzMs, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$plain = $rawMs.ToArray()
$gz.Write($plain, 0, $plain.Length)
$gz.Dispose()
$rawMs.Dispose()

$packed = $gzMs.ToArray()
$gzMs.Dispose()

$key = [System.Text.Encoding]::UTF8.GetBytes('FF2_WebPak_Key_9c4e71a83b2d5f06e1')
for ($i = 0; $i -lt $packed.Length; $i++) {
    $m = ($key[$i % $key.Length] + (($i * 31 + 17) -band 0xFF)) -band 0xFF
    $packed[$i] = $packed[$i] -bxor $m
}

$outDir = Split-Path -Parent $OutFile
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
[System.IO.File]::WriteAllBytes($OutFile, $packed)
