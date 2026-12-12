# BLHTFX - publish this folder to a new GitHub repository (no git install needed).
# Run it yourself in PowerShell:  powershell -ExecutionPolicy Bypass -File tools\publish-github.ps1
# The token is asked for in a hidden prompt, used only for this run and never saved.
# Fine-grained token needs: Administration (Read and write) + Contents (Read and write) on your account.
param(
    [string]$RepoName = "BLHTFX",
    [switch]$Private,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Root = Split-Path -Parent $PSScriptRoot
$Manifest = Get-Content (Join-Path $Root 'thunderstore\manifest.json') -Raw | ConvertFrom-Json
$Version = $Manifest.version_number
$Description = "Legacy weapon fix for BONELAB after the Dec 11 2026 update. Keeps the UltEvents security on. Optional LabFusion sync. By Hanchik."
$Homepage = "https://thunderstore.io/c/bonelab/p/HanchikT/BLHTFX/"
$Topics = @('bonelab', 'bonelab-mod', 'melonloader', 'ultevents', 'labfusion', 'modding', 'unity', 'il2cpp')

# ---------- files to publish ----------
$exclude = '^(bin|obj|dist|\.vs|\.idea)([\\/]|$)'
$files = Get-ChildItem $Root -Recurse -File -Force | ForEach-Object {
    $rel = $_.FullName.Substring($Root.Length + 1)
    if ($rel -notmatch $exclude -and $_.Extension -ne '.user') { [pscustomobject]@{ Rel = $rel.Replace('\', '/'); Full = $_.FullName } }
}
$textExt = '.md', '.yml', '.yaml', '.json', '.cs', '.csproj', '.ps1', '.gitignore', ''

function Get-Content-For($f, $owner) {
    $bytes = [IO.File]::ReadAllBytes($f.Full)
    $ext = [IO.Path]::GetExtension($f.Full).ToLower()
    if ($textExt -contains $ext -or $f.Rel -eq 'LICENSE') {
        $t = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF)
        $t = $t.Replace('ZVatnikV', $owner).Replace('BLHTFX', $RepoName)
        $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($t)
    }
    [Convert]::ToBase64String($bytes)
}

Write-Host "Files to publish ($($files.Count)):" -ForegroundColor Cyan
$files | ForEach-Object { Write-Host "  $($_.Rel)" }

if ($DryRun) {
    $readme = $files | Where-Object Rel -eq 'README.md'
    $sample = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String((Get-Content-For $readme 'OWNER_EXAMPLE')))
    Write-Host "`nDry run: placeholders replaced -> $([regex]::Matches($sample, 'OWNER_EXAMPLE/' + $RepoName).Count) links in README. Nothing was sent." -ForegroundColor Yellow
    return
}

# ---------- token (hidden prompt) ----------
$sec = Read-Host "Paste your GitHub token (hidden)" -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
try { $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
$H = @{ Authorization = "Bearer $token"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28'; 'User-Agent' = 'BLHTFX-publisher' }

function Api($method, $url, $body) {
    $req = @{ Method = $method; Uri = "https://api.github.com$url"; Headers = $H }
    if ($null -ne $body) { $req.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 10 -Compress)); $req.ContentType = 'application/json; charset=utf-8' }
    Invoke-RestMethod @req
}

try {
    $me = Api GET '/user' $null
    $owner = $me.login
    Write-Host "`nLogged in as $owner" -ForegroundColor Green
    $vis = if ($Private) { 'PRIVATE' } else { 'PUBLIC' }
    $ok = Read-Host "Create $vis repo https://github.com/$owner/$RepoName and upload $($files.Count) files + release v${Version}? (y/n)"
    if ($ok -ne 'y') { Write-Host 'Cancelled.'; return }

    # repo
    try {
        Api POST '/user/repos' @{ name = $RepoName; description = $Description; homepage = $Homepage; private = [bool]$Private; auto_init = $true; has_issues = $true; has_wiki = $false } | Out-Null
        Write-Host "Repo created." -ForegroundColor Green
        Start-Sleep -Seconds 3
    } catch {
        if ($_.Exception.Response.StatusCode.value__ -eq 422) { Write-Host "Repo already exists, uploading into it." -ForegroundColor Yellow }
        else { throw }
    }
    $repo = Api GET "/repos/$owner/$RepoName" $null
    $branch = $repo.default_branch

    # one commit with all files (Git Data API)
    $ref = Api GET "/repos/$owner/$RepoName/git/ref/heads/$branch" $null
    $parent = Api GET "/repos/$owner/$RepoName/git/commits/$($ref.object.sha)" $null
    $tree = @()
    foreach ($f in $files) {
        $blob = Api POST "/repos/$owner/$RepoName/git/blobs" @{ content = (Get-Content-For $f $owner); encoding = 'base64' }
        $tree += @{ path = $f.Rel; mode = '100644'; type = 'blob'; sha = $blob.sha }
        Write-Host "  uploaded $($f.Rel)"
    }
    $newTree = Api POST "/repos/$owner/$RepoName/git/trees" @{ base_tree = $parent.tree.sha; tree = $tree }
    $commit = Api POST "/repos/$owner/$RepoName/git/commits" @{ message = "BLHTFX v$Version"; tree = $newTree.sha; parents = @($parent.sha) }
    Api PATCH "/repos/$owner/$RepoName/git/refs/heads/$branch" @{ sha = $commit.sha } | Out-Null
    Write-Host "Committed." -ForegroundColor Green

    # topics
    Api PUT "/repos/$owner/$RepoName/topics" @{ names = $Topics } | Out-Null

    # release with assets
    $log = Get-Content (Join-Path $Root 'thunderstore\CHANGELOG.md') -Raw
    $m = [regex]::Match($log, "(?s)## $([regex]::Escape($Version))\s*(.*?)(?=\n## |\z)")
    $notes = "## BLHTFX v$Version`n`n" + $(if ($m.Success) { $m.Groups[1].Value.Trim() } else { '' }) +
        "`n`n### Install`n- **Thunderstore / r2modman:** HanchikT/BLHTFX`n- **Manual:** put ``BLHTFX.dll`` into ``BONELAB/Mods`` (MelonLoader 0.7.x)."
    $rel = Api POST "/repos/$owner/$RepoName/releases" @{ tag_name = "v$Version"; target_commitish = $branch; name = "BLHTFX v$Version"; body = $notes; make_latest = 'true' }
    $assets = @(
        (Join-Path $Root 'bin\Release\net6.0\BLHTFX.dll'),
        (Get-ChildItem (Join-Path $Root 'dist') -Filter "*BLHTFX-$Version.zip" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName)
    ) | Where-Object { $_ -and (Test-Path $_) }
    foreach ($a in $assets) {
        $name = [IO.Path]::GetFileName($a)
        Invoke-RestMethod -Method POST -Uri "https://uploads.github.com/repos/$owner/$RepoName/releases/$($rel.id)/assets?name=$name" -Headers $H -InFile $a -ContentType 'application/octet-stream' | Out-Null
        Write-Host "  release asset: $name"
    }

    Write-Host "`nDone: https://github.com/$owner/$RepoName" -ForegroundColor Green
    Write-Host "Last manual step: Settings -> General -> Social preview -> upload .github/assets/banner.png" -ForegroundColor Cyan
    Write-Host "Then revoke the token: https://github.com/settings/personal-access-tokens" -ForegroundColor Cyan
}
finally {
    $token = $null; $H = $null
}
