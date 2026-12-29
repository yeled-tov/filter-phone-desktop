# FilterPhone — ניקוי שאריות מדיניות ("מצב ניהול" / "Managed by your organization")
# מסיר את כל המדיניות ש-FilterPhone למחשב כתב, גם אחרי שהתוכנה כבר הוסרה. משתמש רק ברכיבי Windows
# המובנים (רישום, PowerShell, AppLocker). אינו נוגע במדיניות של גורם אחר.
#
# הרצה כמנהל: לחיצה ימנית על Start -> "Terminal (Admin)" / "Windows PowerShell (Admin)", ואז:
#   Set-ExecutionPolicy -Scope Process Bypass -Force
#   .\FilterPhone-Clean-Policies.ps1
# אחרי הסיום: לסגור ולפתוח מחדש את Chrome (או להפעיל מחדש את המחשב) כדי ש-"Managed by your organization"
# ייעלם — Chrome שומר את זה בזיכרון עד הפעלה מחדש.

$ErrorActionPreference = 'Continue'
$HKLM = 'HKLM:\'
$removed = 0

function Remove-Val($path, $name) {
    $full = $HKLM + $path
    if (Test-Path $full) {
        $p = Get-ItemProperty -Path $full -Name $name -ErrorAction SilentlyContinue
        if ($null -ne $p) {
            Remove-ItemProperty -Path $full -Name $name -ErrorAction SilentlyContinue
            Write-Host "  הוסר ערך: $path\$name" -ForegroundColor DarkGray
            $script:removed++
        }
    }
}

function Remove-KeyIfOurs($path) {
    $full = $HKLM + $path
    if (Test-Path $full) {
        Remove-Item -Path $full -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "  הוסר מפתח: $path" -ForegroundColor DarkGray
        $script:removed++
    }
}

function Remove-KeyIfEmpty($path) {
    $full = $HKLM + $path
    if (Test-Path $full) {
        $k = Get-Item $full
        if ($k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0) {
            Remove-Item -Path $full -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host "מנקה מדיניות של FilterPhone..." -ForegroundColor Cyan

# מדיניות Chrome (זה מה שגורם ל-"Managed by your organization")
$chrome = 'SOFTWARE\Policies\Google\Chrome'
foreach ($name in 'QuicAllowed', 'DnsOverHttpsMode', 'DnsOverHttpsTemplates', 'BuiltInDnsClientEnabled', 'ProxyMode', 'IncognitoModeAvailability',
        'BrowserGuestModeEnabled', 'BrowserAddPersonEnabled', 'TaskManagerEndProcessEnabled') {
    Remove-Val $chrome $name
}
# התוספים שהותקנו במדיניות: סינון התמונות של FilterPhone, AdBlocker Ultimate, ו-uBlock Origin Lite של גרסאות ישנות
$extensions = 'bdelejpiohldkkkffacgmkiocgfocnen', 'ohahllgiabjaoigichmmfljhkcfikeof', 'ddkjiahejlhfcafbddmgiahcphecmpfh'
foreach ($id in $extensions) { Remove-KeyIfOurs "$chrome\3rdparty\extensions\$id" }
Remove-KeyIfEmpty "$chrome\3rdparty\extensions"
Remove-KeyIfEmpty "$chrome\3rdparty"
function Remove-Entries($list, $isOurs) {
    $full = $HKLM + $list
    if (-not (Test-Path $full)) { return }
    # Chrome קורא רשימה כערכים 1, 2, 3... עד המספר החסר הראשון, ולכן מה שנשאר (של גורם אחר) נכתב שוב ברצף
    $key = Get-Item $full
    $names = @($key.GetValueNames() | Where-Object { $_ -match '^\d+$' } | Sort-Object { [int]$_ })
    $keep = @($names | ForEach-Object { $key.GetValue($_) } | Where-Object { -not (& $isOurs $_) })
    if ($keep.Count -lt $names.Count) {
        $names | ForEach-Object { Remove-ItemProperty -Path $full -Name $_ }
        for ($i = 0; $i -lt $keep.Count; $i++) { Set-ItemProperty -Path $full -Name "$($i + 1)" -Value $keep[$i] }
        $script:removed += $names.Count - $keep.Count
    }
    Remove-KeyIfEmpty $list
}
Remove-Entries "$chrome\ExtensionInstallForcelist" { param($v) ($v -split ';')[0] -in $extensions }
# המתנת הגלישה עד שהסינון מותקן: רק אם FilterPhone סימן שהיא שלו
if ((Get-ItemProperty 'HKLM:\SOFTWARE\FilterPhone Desktop' -ErrorAction SilentlyContinue).BrowsingHeld -eq 1) {
    Remove-Entries "$chrome\URLBlocklist" { param($v) $v -eq '*' }
}
# האתרים שהותקנו כתוכנה מחנות התוכנות (רשימה אחת, בפורמט JSON); רשומות של גורם אחר נשארות
$sites = 'https://m365.cloud.microsoft/', 'https://docs.google.com/document/', 'https://docs.google.com/spreadsheets/',
    'https://chatgpt.com/', 'https://gemini.google.com/app', 'https://claude.ai/',
    'https://web.whatsapp.com/', 'https://mail.google.com/mail/', 'https://www.sefaria.org.il/',
    'https://translate.google.com/', 'https://calendar.google.com/'
$apps = (Get-ItemProperty ($HKLM + $chrome) -ErrorAction SilentlyContinue).WebAppInstallForceList
if ($apps) {
    $all = @(ConvertFrom-Json $apps | ForEach-Object { $_ })
    $keep = @($all | Where-Object { $_.url -notin $sites })
    if ($keep.Count -eq 0) { Remove-Val $chrome 'WebAppInstallForceList' }
    elseif ($keep.Count -lt $all.Count) {
        Set-ItemProperty ($HKLM + $chrome) 'WebAppInstallForceList' (ConvertTo-Json $keep -Compress)
        $removed += $all.Count - $keep.Count
    }
}
Remove-KeyIfEmpty $chrome

# חסימת חנות Microsoft, חסימת התקנת אפליקציות, והפניית קישורים לדפדפן
Remove-Val 'SOFTWARE\Policies\Microsoft\WindowsStore' 'RemoveWindowsStore'
Remove-KeyIfEmpty 'SOFTWARE\Policies\Microsoft\WindowsStore'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\Appx' 'BlockNonAdminUserInstall'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\System' 'DefaultAssociationsConfiguration'

# האפשרויות הנוספות ל-Windows (Copilot, ווידג'טים, Spotlight, חיפוש, אחסון נשלף)
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' 'TurnOffWindowsCopilot'
Remove-Val 'SOFTWARE\Policies\Microsoft\Dsh' 'AllowNewsAndInterests'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsSpotlightFeatures'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableSpotlightCollectionOnDesktop'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\Explorer' 'DisableSearchBoxSuggestions'
Remove-Val 'SOFTWARE\Policies\Microsoft\Windows\Windows Search' 'ConnectedSearchUseWeb'
Remove-KeyIfOurs 'SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}'

# מפתחות ההסכמה וההגדרות של FilterPhone
Remove-KeyIfOurs 'SOFTWARE\FilterPhone Desktop'

# מדיניות AppLocker שהוחלה דרך ה-CSP (WMI bridge) — מקור נוסף ל"מצב ניהול"
$csp = "root\cimv2\mdm\dmmap"
$parent = "./Vendor/MSFT/AppLocker/ApplicationLaunchRestrictions/FilterPhone"
foreach ($c in @(@('MDM_AppLocker_ApplicationLaunchRestrictions01_EXE03','EXE'),
                 @('MDM_AppLocker_ApplicationLaunchRestrictions01_StoreApps03','StoreApps'))) {
    Get-CimInstance -Namespace $csp -ClassName $c[0] -Filter "ParentID='$parent' and InstanceID='$($c[1])'" -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-CimInstance $_ -ErrorAction SilentlyContinue; Write-Host "  הוסרה מדיניות AppLocker (CSP): $($c[1])" -ForegroundColor DarkGray; $removed++ }
}

# מדיניות AppLocker מקומית — מנקים רק אם היא של FilterPhone
try {
    Import-Module AppLocker -ErrorAction Stop
    $local = (Get-AppLockerPolicy -Local -Xml)
    if ($local -match 'FilterPhone') {
        $empty = Join-Path $env:TEMP 'fp-empty-applocker.xml'
        '<AppLockerPolicy Version="1"></AppLockerPolicy>' | Set-Content -Path $empty -Encoding UTF8
        Set-AppLockerPolicy -XmlPolicy $empty -ErrorAction SilentlyContinue
        Remove-Item $empty -ErrorAction SilentlyContinue
        Write-Host "  נוקתה מדיניות AppLocker מקומית" -ForegroundColor DarkGray
        $removed++
    }
} catch { }

gpupdate /target:computer /force | Out-Null

Write-Host ""
if ($removed -gt 0) {
    Write-Host "בוצע. הוסרו $removed פריטי מדיניות של FilterPhone." -ForegroundColor Green
} else {
    Write-Host "לא נמצאו שאריות מדיניות של FilterPhone (אולי כבר נוקו)." -ForegroundColor Green
}
Write-Host 'סגרו ופתחו מחדש את Chrome (או הפעילו מחדש את המחשב) כדי ש-"Managed by your organization" ייעלם.' -ForegroundColor Green
