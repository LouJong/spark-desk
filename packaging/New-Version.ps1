#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidateSet('patch', 'minor', 'major')]
    [string]$Bump
)

$ErrorActionPreference = 'Stop'
function Invoke-VersionGit {
    & git @args
    if ($LASTEXITCODE) { throw "Git 操作失败 ($args)" }
}

Push-Location -LiteralPath (Join-Path $PSScriptRoot '..')
try {
    $project = (Resolve-Path '.\SparkDesk.csproj').Path
    $log = (Resolve-Path '.\CHANGELOG.md').Path
    $xml = [IO.File]::ReadAllText($project)
    $old = ([xml]$xml).Project.PropertyGroup.Version
    if ($old -notmatch '^\d+\.\d+\.\d+$') { throw '项目版本需要使用 X.Y.Z 格式。' }
    $v = [version]$old
    $next = switch ($Bump) {
        'patch' { '{0}.{1}.{2}' -f $v.Major, $v.Minor, ($v.Build + 1) }
        'minor' { '{0}.{1}.0' -f $v.Major, ($v.Minor + 1) }
        'major' { '{0}.0.0' -f ($v.Major + 1) }
    }
    $tag = "v$next"
    if (Invoke-VersionGit tag --list $tag) { throw "标签 $tag 已存在，不能覆盖。" }
    if (!$PSCmdlet.ShouldProcess("v$old -> $tag", '升级版本、编译并在本地创建提交和标签')) { return }
    if ((Invoke-VersionGit branch --show-current) -ne 'main') { throw '请在 main 分支创建版本。' }
    if (Invoke-VersionGit status --porcelain) { throw '请先提交所有改动，包括更新记录。' }

    $text = [IO.File]::ReadAllText($log)
    $draft = [regex]::Match($text, '(?ms)^## 未发布[ \t]*\r?\n(?<notes>.*?)(?=^## |\z)')
    $notes = $draft.Groups['notes'].Value.Trim()
    if (!$notes) { throw '请在 CHANGELOG.md 的“未发布”下填写更新说明并提交。' }
    if ($text.Contains("## $tag ")) { throw "更新记录已包含 $tag。" }
    $eol = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $heading = "## $tag - $(Get-Date -Format 'yyyy-MM-dd')"
    $entry = @('## 未发布', '', $heading, '', $notes, '', '') -join $eol
    $updated = $xml.Replace("<Version>$old</Version>", "<Version>$next</Version>")
    if ($updated -eq $xml) { throw '无法定位项目版本。' }
    $utf8 = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText($project, $updated, $utf8)
    [IO.File]::WriteAllText($log, $text.Remove($draft.Index, $draft.Length).Insert($draft.Index, $entry), $utf8)

    dotnet build $project -c Release
    if ($LASTEXITCODE) { throw '构建失败，已保留修改，未创建版本提交和标签。' }
    $exe = Get-Item -LiteralPath '.\bin\Release\net9.0-windows\SparkDesk.exe'
    if ($exe.VersionInfo.ProductVersion -ne $next) { throw '程序版本校验失败，未创建标签。' }
    Invoke-VersionGit diff --check -- SparkDesk.csproj CHANGELOG.md
    Invoke-VersionGit commit --only -m "发布火花助手 $tag" -- SparkDesk.csproj CHANGELOG.md
    Invoke-VersionGit tag -a $tag -m "火花助手 $tag" -m $notes
    Write-Output "本地版本已就绪。核对后可执行 git push --atomic origin main refs/tags/$tag"
}
finally {
    Pop-Location
}
