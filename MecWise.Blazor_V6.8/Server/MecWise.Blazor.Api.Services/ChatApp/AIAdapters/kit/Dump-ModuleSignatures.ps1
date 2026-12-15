<#
.SYNOPSIS
    Dumps the callable server-BO surface of a MecWise module DLL, for AI-adapter authoring.

.DESCRIPTION
    An adapter reaches module code through its own reflection dispatcher (see
    ClaimsMedicalAdapter.Exec): Assembly.Load -> GetType -> Activator.CreateInstance as
    ScreenService -> match a PUBLIC INSTANCE method by NAME + PARAMETER COUNT -> Invoke.

    This script shows exactly what that dispatcher can see, and flags the cases where it
    would silently pick the wrong thing or fail. It only reads metadata -- no module code
    is executed.

    Reflection is done with Assembly.LoadFrom against the DEPLOYED bin, so what you see is
    what the running site actually has. Do NOT add an AssemblyResolve handler: the LoadFrom
    context already probes sibling DLLs, and a handler recurses into a StackOverflow.

.PARAMETER Assembly
    Module assembly: short name ("MecWise.HR.Recruitment.Server"), file name, or full path.

.PARAMETER Screen
    A designer SCRN_ID. Looks up its BO in EPF_SCRN_EVENTS.PROG_ID and swaps .Client->.Server
    to derive the assembly + class, so you don't have to guess which BO a screen uses.

.PARAMETER Class
    Wildcard filter on class name. Default: all ScreenService subclasses.

.PARAMETER Method
    Wildcard filter on method name.

.PARAMETER Inherited
    Also show members inherited from ScreenService/base classes. Off by default -- the base
    surface is large, generic, and almost never what an adapter calls.

.PARAMETER NonScreenService
    Also show classes that do NOT derive from ScreenService. Off by default. Turn on when
    hunting a headless helper (claims' CommonOCRClass is a ScreenService, but not all are).

.PARAMETER Bin
    Folder to reflect over. Defaults to the deployed API bin.

.PARAMETER Out
    Write a markdown report here as well as to the console.

.EXAMPLE
    .\Dump-ModuleSignatures.ps1 -List
    .\Dump-ModuleSignatures.ps1 -Assembly MecWise.HR.Recruitment.Server
    .\Dump-ModuleSignatures.ps1 -Screen REC_REQ_POS_DETL_PERM_BLZ
    .\Dump-ModuleSignatures.ps1 -Assembly MecWise.HR.IndividualClaims.Server -Method "*Treat*"
    .\Dump-ModuleSignatures.ps1 -Assembly MecWise.HR.Recruitment.Server -Out .\recruit-api.md
#>
[CmdletBinding(DefaultParameterSetName = 'ByAssembly')]
param(
    [Parameter(ParameterSetName = 'ByAssembly', Position = 0)]
    [string]$Assembly,

    [Parameter(ParameterSetName = 'ByScreen', Mandatory = $true)]
    [string]$Screen,

    [Parameter(ParameterSetName = 'List', Mandatory = $true)]
    [switch]$List,

    [string]$Class = '*',
    [string]$Method = '*',
    [switch]$Inherited,
    [switch]$NonScreenService,

    [string]$Bin = 'C:\LowCode\MecWiseHRV68_STD\MecWise.Blazor\APIServices\bin',
    [string]$Out,

    [string]$SqlServer = 'DESKTOP-9KCFIUQ\SQL2025',
    [string]$Database  = 'MecWiseHRV68_STD'
)

$ErrorActionPreference = 'Stop'
$md = New-Object System.Collections.ArrayList

# $markdown is deliberately untyped: a [string]-typed parameter coerces $null to '',
# which would silently write a blank line into the report for every unannotated call.
function Say([string]$text, [string]$colour = 'Gray', $markdown = $null) {
    Write-Host $text -ForegroundColor $colour
    if ($null -ne $markdown) { [void]$md.Add([string]$markdown) } else { [void]$md.Add($text) }
}

if (-not (Test-Path $Bin)) { throw "Bin folder not found: $Bin" }

# ---------------------------------------------------------------- list mode
if ($List) {
    Write-Host "Module assemblies in $Bin`n" -ForegroundColor Cyan
    Get-ChildItem $Bin -Filter 'MecWise.*.dll' |
        Where-Object { $_.Name -match '\.Server\.dll$' -or $_.Name -match 'Engine\.dll$' } |
        Sort-Object Name |
        Select-Object @{n = 'Assembly'; e = { $_.BaseName } },
                      @{n = 'KB'; e = { [math]::Round($_.Length / 1KB) } },
                      @{n = 'Built'; e = { $_.LastWriteTime.ToString('yyyy-MM-dd') } } |
        Format-Table -AutoSize
    return
}

# ------------------------------------------------- screen -> BO class lookup
$classFromScreen = $null
if ($PSCmdlet.ParameterSetName -eq 'ByScreen') {
    $sql = "SET NOCOUNT ON; SELECT DISTINCT PROG_ID FROM EPF_SCRN_EVENTS WHERE SCRN_ID = '$($Screen -replace "'", "''")' AND PROG_ID IS NOT NULL AND PROG_ID <> ''"
    $rows = @(sqlcmd -S $SqlServer -d $Database -E -C -W -h -1 -Q $sql 2>$null |
              Where-Object { $_ -and $_.Trim() -and $_ -notmatch '^\(' })

    if ($rows.Count -eq 0) {
        Write-Host "No BO is wired to screen '$Screen' (no EPF_SCRN_EVENTS.PROG_ID row)." -ForegroundColor Yellow
        Write-Host "That usually means it is a pure-metadata screen: the generic FormActionPlugin" -ForegroundColor Yellow
        Write-Host "path already handles it and it needs NO adapter. Verify before concluding --" -ForegroundColor Yellow
        Write-Host "check the grid/detail siblings of this screen, they may carry the BO instead." -ForegroundColor Yellow
        return
    }

    $progId = $rows[0].Trim()
    Write-Host "Screen $Screen -> client BO $progId" -ForegroundColor Cyan
    $serverType = $progId -replace '\.Client\.', '.Server.'
    # Namespace is everything but the last segment; assembly name matches the namespace here.
    $parts = $serverType.Split('.')
    $classFromScreen = $parts[-1]
    $Assembly = ($parts[0..($parts.Length - 2)] -join '.')
    Write-Host "         -> server $Assembly / $classFromScreen`n" -ForegroundColor Cyan
    if ($Class -eq '*') { $Class = $classFromScreen }
}

if (-not $Assembly) { throw "Specify -Assembly, -Screen, or -List." }

# ------------------------------------------------------------- load assembly
$path = if (Test-Path $Assembly) { (Resolve-Path $Assembly).Path }
        elseif ($Assembly -like '*.dll') { Join-Path $Bin $Assembly }
        else { Join-Path $Bin "$Assembly.dll" }

if (-not (Test-Path $path)) { throw "Assembly not found: $path  (try -List)" }

$file = Get-Item $path
$asm  = [System.Reflection.Assembly]::LoadFrom($path)

Say ("# " + $asm.GetName().Name) Cyan ("# " + $asm.GetName().Name)
Say ("Deployed: {0}  ({1:N0} bytes, built {2:yyyy-MM-dd HH:mm})" -f $file.FullName, $file.Length, $file.LastWriteTime) DarkGray
Say "" Gray ""

try   { $types = @($asm.GetTypes()) }
catch [System.Reflection.ReflectionTypeLoadException] {
    $types = @($_.Exception.Types | Where-Object { $_ -ne $null })
    $missing = @($_.Exception.LoaderExceptions | ForEach-Object { $_.Message } | Select-Object -Unique)
    Say ("[!] PARTIAL load -- {0} type(s) readable, some dependencies missing:" -f $types.Count) Yellow
    $missing | Select-Object -First 5 | ForEach-Object { Say ("    $_") DarkYellow }
    Say "" Gray ""
}

function Derives-From([Type]$t, [string]$baseName) {
    $b = $t.BaseType
    while ($b) { if ($b.Name -eq $baseName) { return $true }; $b = $b.BaseType }
    return $false
}

function Pretty-Type([Type]$t) {
    switch ($t.Name) {
        'Void'    { return 'void' }
        'String'  { return 'string' }
        'Int32'   { return 'int' }
        'Int64'   { return 'long' }
        'Boolean' { return 'bool' }
        'Decimal' { return 'decimal' }
        'Double'  { return 'double' }
        'Object'  { return 'object' }
        default   {
            if ($t.IsGenericType) {
                $n = $t.Name -replace '`\d+$', ''
                $a = ($t.GetGenericArguments() | ForEach-Object { Pretty-Type $_ }) -join ', '
                return "$n<$a>"
            }
            return $t.Name
        }
    }
}

# Rough bucketing to suggest a recipe order. A hint for reading, never a substitute for the BO.
function Role-Of([string]$name) {
    switch -Regex ($name) {
        '^(GetNew|Gen).*(RunNo|SrlNo|No)$' { return 'numbering' }
        '^(Valid|Check|Chk|Has|Is|Can)'    { return 'validate' }
        '^(Save|Insert|Update|Upd|Del|Remove|Post|Submit)' { return 'write' }
        '^(Fill|List|Load|Populate)'       { return 'options' }
        '^Get'                             { return 'lookup' }
        default                            { return '' }
    }
}

$roleOrder = @{ 'validate' = 0; 'numbering' = 1; 'write' = 2; 'options' = 3; 'lookup' = 4; '' = 5 }

$screenServiceTypes = @($types | Where-Object { Derives-From $_ 'ScreenService' })

# Deliberately NOT filtering on IsPublic. Many module BOs are declared `internal`
# (MecWise.HR.Recruitment.Server.RECRUIT_POS_DETL_BLZ is one) and are still perfectly
# reachable: Assembly.GetType returns internal types and Activator.CreateInstance
# constructs them in full trust -- which is how the platform's own
# EpfScreenService.ExecFunction reaches them. Filtering them out hides the real target.
$candidates = @($types | Where-Object {
    $_.IsClass -and -not $_.IsNested -and $_.Name -like $Class -and
    ($NonScreenService -or (Derives-From $_ 'ScreenService'))
} | Sort-Object Name)

Say ("{0} type(s); {1} derive from ScreenService (adapter-reachable)." -f $types.Count, $screenServiceTypes.Count) White
if (-not $NonScreenService -and $types.Count -ne $screenServiceTypes.Count) {
    Say ("Hiding {0} non-ScreenService type(s) -- re-run with -NonScreenService to see them." -f ($types.Count - $screenServiceTypes.Count)) DarkGray
}
Say "" Gray ""

if ($candidates.Count -eq 0) { Say "No class matched -Class '$Class'." Yellow; return }

$warnings = New-Object System.Collections.ArrayList

foreach ($t in $candidates) {

    $isScreenService = Derives-From $t 'ScreenService'
    $vis = if ($t.IsPublic) { 'public' } else { 'internal' }
    $header = "## {0}   ({1}){2}" -f $t.Name, $vis, $(if (-not $isScreenService) { "   [NOT a ScreenService]" } else { "" })
    Say "" Gray ""
    Say $header Cyan
    if (-not $t.IsPublic) {
        Say "  [i] internal class -- still reachable (GetType + Activator.CreateInstance work in full trust)." DarkGray
    }

    # The dispatcher does Activator.CreateInstance(type) with no args.
    $ctor = $t.GetConstructor([Type]::EmptyTypes)
    if ($isScreenService -and -not $ctor) {
        $w = "$($t.Name): no public parameterless constructor -- Activator.CreateInstance in the adapter's Exec will throw."
        Say "  [!] $w" Red
        [void]$warnings.Add($w)
    }
    if (-not $isScreenService) {
        Say "  [!] Not a ScreenService: the adapter's Exec casts to ScreenService and will fail on this type." Yellow
    }

    $flags = [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::Instance
    if (-not $Inherited) { $flags = $flags -bor [System.Reflection.BindingFlags]::DeclaredOnly }

    $methods = @($t.GetMethods($flags) | Where-Object {
        -not $_.IsSpecialName -and $_.Name -like $Method -and
        $_.DeclaringType.Name -ne 'Object'
    })

    # Exec matches on NAME + PARAMETER COUNT, so name+arity collisions are silently resolved
    # by FirstOrDefault -- i.e. the dispatcher may call an overload you did not mean.
    $arityGroups = @{}
    foreach ($m in $methods) {
        $k = "$($m.Name)/$($m.GetParameters().Count)"
        if (-not $arityGroups.ContainsKey($k)) { $arityGroups[$k] = 0 }
        $arityGroups[$k]++
    }

    $statics = @($t.GetMethods([System.Reflection.BindingFlags]::Public -bor
                               [System.Reflection.BindingFlags]::Static -bor
                               [System.Reflection.BindingFlags]::DeclaredOnly) |
                 Where-Object { -not $_.IsSpecialName -and $_.Name -like $Method })

    if ($methods.Count -eq 0 -and $statics.Count -eq 0) {
        Say "  (no methods matched)" DarkGray
        continue
    }

    $sorted = $methods | Sort-Object @{ e = { $roleOrder[(Role-Of $_.Name)] } }, Name

    foreach ($m in $sorted) {
        $ps = $m.GetParameters()
        $sig = ($ps | ForEach-Object {
            # ByRef types report as "Double&" -- unwrap to the element type and show the modifier.
            $mod = ''
            $ptype = $_.ParameterType
            if ($ptype.IsByRef) {
                $mod = if ($_.IsOut) { 'out ' } else { 'ref ' }
                $ptype = $ptype.GetElementType()
            }
            $pt = Pretty-Type $ptype
            $opt = ''
            if ($_.IsOptional) {
                $dv = $_.DefaultValue
                $shown = if ($null -eq $dv) { 'null' }
                         elseif ($dv -is [string]) { '"' + $dv + '"' }
                         elseif ($dv -is [bool]) { if ($dv) { 'true' } else { 'false' } }
                         else { [string]$dv }
                $opt = " = $shown"
            }
            "$mod$pt $($_.Name)$opt"
        }) -join ', '

        $role = Role-Of $m.Name
        $tag  = if ($role) { "  [$role]" } else { '' }

        $line = "  {0} {1}({2}){3}" -f (Pretty-Type $m.ReturnType), $m.Name, $sig, $tag
        Say $line DarkGray ("- ``{0} {1}({2})``{3}" -f (Pretty-Type $m.ReturnType), $m.Name, $sig, $tag)

        if ($arityGroups["$($m.Name)/$($ps.Count)"] -gt 1) {
            $w = "$($t.Name).$($m.Name) has $($arityGroups["$($m.Name)/$($ps.Count)"]) overloads with $($ps.Count) parameter(s) -- Exec matches on name+count and will pick whichever reflection returns first. Disambiguate before calling."
            Say "      [!] AMBIGUOUS ARITY -- Exec picks the first match, not necessarily this one." Red
            if ($warnings -notcontains $w) { [void]$warnings.Add($w) }
        }
        foreach ($p in $ps) {
            if ($p.ParameterType.IsByRef) {
                $w = "$($t.Name).$($m.Name) has a ref/out parameter ('$($p.Name)') -- the adapter's Exec coerces by value and cannot return it."
                Say "      [!] ref/out parameter '$($p.Name)' -- not supported by Exec." Red
                if ($warnings -notcontains $w) { [void]$warnings.Add($w) }
            }
        }
        if ($ps | Where-Object { $_.IsOptional }) {
            Say "      [i] optional parameter(s) -- Exec matches on exact count, so pass every one." DarkYellow
        }
    }

    if ($statics.Count -gt 0) {
        Say "" Gray ""
        Say "  Static methods -- NOT reachable: Exec looks up Public|Instance only." DarkYellow
        foreach ($m in $statics) {
            $sig = ($m.GetParameters() | ForEach-Object { "$(Pretty-Type $_.ParameterType) $($_.Name)" }) -join ', '
            Say ("    static {0} {1}({2})" -f (Pretty-Type $m.ReturnType), $m.Name, $sig) DarkGray
        }
    }
}

Say "" Gray ""
if ($warnings.Count -gt 0) {
    Say "## Traps to resolve before writing calls" Red
    foreach ($w in $warnings) { Say "  [!] $w" Red ("- **$w**") }
} else {
    Say "No dispatcher traps found in the matched surface." Green
}

Say "" Gray ""
Say "Reminder: a signature proves a method EXISTS, not that it is safe to call headless." DarkGray
Say "Read the BO for order and side effects, and check whether the save proc validates." DarkGray

if ($Out) {
    $md -join "`r`n" | Out-File -FilePath $Out -Encoding utf8
    Write-Host "`nWritten: $Out" -ForegroundColor Green
}