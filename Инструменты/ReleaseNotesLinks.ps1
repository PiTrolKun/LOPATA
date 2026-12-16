function Convert-ReleaseTaskLinks {
    param([string]$Text, [string]$Repository, [string]$Tag)

    $links = [Collections.Generic.List[object]]::new()
    $pattern = '\[Принятое ТЗ\]\((?<target><[^<>\r\n]+>|[^()\r\n]+)\)'
    $blob = "https://github.com/$Repository/blob/"
    $converted = [regex]::Replace($Text, $pattern, {
        param($match)

        $target = $match.Groups['target'].Value.Trim().Trim('<', '>')
        if ($target.StartsWith($blob, [StringComparison]::OrdinalIgnoreCase)) {
            $path = ($target.Substring($blob.Length) -split '/', 2)[1]
        }
        else {
            $path = $target -creplace '^(?:(?:\.\./)+|\./|/)', ''
        }
        $segments = @($path -split '/' | ForEach-Object { [uri]::UnescapeDataString($_) })
        if ($segments.Count -lt 3 -or $segments[0] -cne 'ТЗ' -or $segments[1] -cne 'Архив' -or
            $segments[-1] -notmatch '\.md$' -or
            @($segments | Where-Object { !$_ -or $_ -in '.', '..' -or $_ -match '[/\\\p{Cc}]' }).Count -gt 0) {
            throw "Ссылка «Принятое ТЗ» должна вести к Markdown-файлу в ТЗ/Архив. Указано $target"
        }
        $encodedPath = ($segments | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/'
        $url = "$blob$Tag/$encodedPath"
        $links.Add([pscustomobject]@{ EncodedPath = $encodedPath; Url = $url })
        return "[Принятое ТЗ]($url)"
    })
    if ([regex]::Matches($Text, '\[Принятое ТЗ\]').Count -ne $links.Count) {
        throw 'Оформите «Принятое ТЗ» прямой Markdown-ссылкой на архивный файл.'
    }

    [pscustomobject]@{ Text = $converted; Links = $links.ToArray() }
}

function Assert-ReleaseTaskFiles {
    param([string]$Repository, [string]$Ref, [object[]]$Links, [scriptblock]$GitHub)

    $encodedRef = [uri]::EscapeDataString($Ref)
    foreach ($path in ($Links.EncodedPath | Sort-Object -CaseSensitive -Unique)) {
        try {
            $type = & $GitHub @('api', "repos/$Repository/contents/${path}?ref=$encodedRef", '--jq', '.type')
        }
        catch {
            throw "Не удалось подтвердить наличие файла «Принятое ТЗ» в $Ref. Путь $path. $($_.Exception.Message)"
        }
        if ($type -cne 'file') {
            throw "Файл «Принятое ТЗ» отсутствует в $Ref. Путь $path"
        }
    }
}

function Assert-ReleaseTaskTag {
    param([string]$Repository, [string]$Tag, [string]$SourceCommit, [scriptblock]$GitHub)

    $encodedTag = [uri]::EscapeDataString("refs/tags/$Tag")
    $tagCommit = & $GitHub @('api', "repos/$Repository/commits/$encodedTag", '--jq', '.sha')
    if ($tagCommit -cne $SourceCommit) {
        throw "Тег $Tag указывает на $tagCommit. Ожидался коммит $SourceCommit."
    }
}

function Assert-ReleaseTaskTargets {
    param([string]$Repository, [string]$Tag, [string]$SourceCommit, [object[]]$Links, [scriptblock]$GitHub)

    if (!$Links.Count) { return }
    Assert-ReleaseTaskFiles -Repository $Repository -Ref $SourceCommit -Links $Links -GitHub $GitHub
    $refs = & $GitHub @('api', "repos/$Repository/git/matching-refs/tags/$Tag") | Out-String | ConvertFrom-Json
    if ($refs.ref -ccontains "refs/tags/$Tag") {
        Assert-ReleaseTaskTag -Repository $Repository -Tag $Tag -SourceCommit $SourceCommit -GitHub $GitHub
    }
}

function Assert-ReleaseTaskDraft {
    param($Draft, [string]$Tag, [string]$SourceCommit, $Notes)

    if (!$Notes.Links.Count) { return }
    if (!$Draft.draft -or $Draft.tag_name -cne $Tag -or $Draft.target_commitish -cne $SourceCommit -or
        ([string]$Draft.body).Replace("`r`n", "`n").Trim() -cne $Notes.Text.Replace("`r`n", "`n").Trim()) {
        throw 'Тег, коммит или описание черновика не совпадают с данными выпуска. Выпуск остаётся черновиком.'
    }
}

function Assert-RenderedReleaseTaskLinks {
    param([string]$Html, [object[]]$Links)

    $actual = @(
        foreach ($anchor in [regex]::Matches($Html, '(?is)<a\b(?<attrs>[^>]*)>(?<label>.*?)</a>')) {
            $label = [net.webutility]::HtmlDecode($anchor.Groups['label'].Value).Trim()
            if ($label -cne 'Принятое ТЗ') { continue }
            $href = [regex]::Match($anchor.Groups['attrs'].Value, '(?i)\shref\s*=\s*"(?<url>[^"]*)"')
            [net.webutility]::HtmlDecode($href.Groups['url'].Value)
        }
    )
    if ($actual.Count -ne $Links.Count) {
        throw 'GitHub отрисовал другое количество ссылок «Принятое ТЗ».'
    }
    for ($index = 0; $index -lt $Links.Count; $index++) {
        if ($actual[$index] -cne $Links[$index].Url) {
            throw "GitHub отрисовал ссылку «Принятое ТЗ» с адресом $($actual[$index]). Ожидался $($Links[$index].Url)."
        }
    }
}

function Assert-PublishedReleaseTaskLinks {
    param([string]$Repository, [string]$Tag, [string]$SourceCommit, [object[]]$Links, [scriptblock]$GitHub)

    if (!$Links.Count) { return }
    try {
        Assert-ReleaseTaskTag -Repository $Repository -Tag $Tag -SourceCommit $SourceCommit -GitHub $GitHub
        Assert-ReleaseTaskFiles -Repository $Repository -Ref "refs/tags/$Tag" -Links $Links -GitHub $GitHub
        $release = & $GitHub @('api', "repos/$Repository/releases/tags/$Tag", '-H', 'Accept: application/vnd.github.full+json') |
            Out-String | ConvertFrom-Json
        if ($release.tag_name -cne $Tag -or $release.draft -ne $false) {
            throw "GitHub не вернул опубликованный выпуск $Tag."
        }
        Assert-RenderedReleaseTaskLinks -Html $release.body_html -Links $Links
    }
    catch {
        throw "Команда публикации $Tag уже выполнена. Проверка опубликованной ссылки «Принятое ТЗ» не пройдена. $($_.Exception.Message)"
    }
}
