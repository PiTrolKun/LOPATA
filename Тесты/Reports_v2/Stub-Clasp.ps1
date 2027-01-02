# Tests only. This file does not run clasp.
$ErrorActionPreference='Stop'
switch ($args[0]) {
    '--version' { '3.4.1' }
    'show-authorized-user' { '{"loggedIn":true,"email":"fixture@example.invalid"}' }
    'create-script' { Set-Content -LiteralPath '.clasp.json' -Value '{"scriptId":"synthetic_script_000001"}' }
    'clone-script' {
        Set-Content -LiteralPath '.clasp.json' -Value (@{scriptId=$args[1]} | ConvertTo-Json)
        Set-Content -LiteralPath 'Code.js' -Value "var existing = '$env:REPORTS_STUB_STATE'"
        if ($env:REPORTS_STUB_STATE -eq 'different') { Set-Content -LiteralPath 'Binding.js' -Value "const target = 'Production'" }
        if ($env:REPORTS_STUB_STATE -eq 'unknown') { Set-Content -LiteralPath 'Unrelated.js' -Value 'function unrelated() {}' }
    }
    'list-versions' { '0 versions' }
    'list-deployments' { '0 deployments' }
    'show-file-status' { '{"filesToPush":["appsscript.json","Code.gs","Owner.gs","Schema.gs","Binding.gs"]}' }
    'push' {
        if ($args[1] -ne '--force') { throw 'Unexpected command' }
        'Pushed'
    }
    default { throw 'Unknown command' }
}
