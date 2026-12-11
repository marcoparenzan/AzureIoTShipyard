<#
.SYNOPSIS
    Libreria runtime condivisa da tutte le procedure PowerShell Shipyard.
.DESCRIPTION
    Centralizza parametri d'ambiente, Azure CLI, MFA, WSL, guida tutorial e
    generazione X.509. Le funzioni lanciano eccezioni su risultati non validi,
    così il runner può interrompere la procedura tramite exit code.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if ($IsWindows -or $env:OS -eq 'Windows_NT') {
    # Un processo avviato prima di un'installazione (az, kubectl, k9s via winget/MSI) eredita il PATH vecchio e non vede gli strumenti nuovi,
    # e chiudere l'app non basta se la lancia un terminale o VS Code gia' aperti. Si aggiungono le voci di sistema e utente mancanti.
    $currentPathEntries = @($env:Path -split ';' | Where-Object { $_ })
    foreach ($scope in 'Machine', 'User') {
        foreach ($entry in @([Environment]::GetEnvironmentVariable('Path', $scope) -split ';' | Where-Object { $_ })) {
            $expanded = [Environment]::ExpandEnvironmentVariables($entry)
            if ($currentPathEntries -notcontains $expanded) { $env:Path += ";$expanded"; $currentPathEntries += $expanded }
        }
    }
}

function Get-ShipyardValue {
    # Legge il contratto console/script: prima ambiente, poi default; i valori
    # obbligatori mancanti producono un errore con indicazione operativa.
    param(
        [Parameter(Mandatory)][string]$Name,
        [string]$Default,
        [switch]$Optional
    )

    $value = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrWhiteSpace($value)) { $value = $Default }
    if (-not $Optional -and [string]::IsNullOrWhiteSpace($value)) {
        throw "Parametro mancante. Impostare la variabile d'ambiente '$Name' o avviare lo step dalla console Shipyard."
    }
    return $value
}

function ConvertTo-ShipyardNamePart {
    <# Normalizza una parte di nome Azure senza nascondere modifiche significative. #>
    param([Parameter(Mandatory)][string]$Value)

    $normalized = $Value.Trim().ToLowerInvariant() -replace '[^a-z0-9-]', '-'
    $normalized = $normalized -replace '-+', '-'
    $normalized = $normalized.Trim('-')
    if ([string]::IsNullOrWhiteSpace($normalized)) {
        throw "Il valore '$Value' non contiene caratteri utilizzabili in un nome Azure."
    }
    return $normalized
}

function New-ShipyardResourceName {
    <#
    Applica la regola comune <project>-<ruolo>-<regione>. Compact serve solo
    per servizi che vietano i trattini (per esempio Storage Account e ACR).
    #>
    param(
        [Parameter(Mandatory)][string]$ProjectName,
        [Parameter(Mandatory)][string]$Role,
        [string]$Region = '',
        [switch]$Compact,
        [ValidateRange(3, 90)][int]$MaxLength = 90
    )

    $name = @(
        ConvertTo-ShipyardNamePart $ProjectName
        ConvertTo-ShipyardNamePart $Role
        # Region opzionale: se assente il token viene omesso, senza trattini doppi.
        if (-not [string]::IsNullOrWhiteSpace($Region)) { ConvertTo-ShipyardNamePart ($Region -replace '\s', '') }
    ) -join '-'
    if ($Compact) { $name = $name -replace '-', '' }
    if ($name.Length -gt $MaxLength) { $name = $name.Substring(0, $MaxLength).TrimEnd('-') }
    return $name
}

function Write-ShipyardResource {
    <#
    Segnala all'applicazione una risorsa creata o riusata: il runner desktop la
    registra nell'inventario del progetto. Value e' il valore che i parametri
    delle altre procedure si aspettano (nome oppure ID ARM, a seconda del tipo).
    Kind usa i nomi delle sorgenti browse (azureResourceGroup, azureIotHub, ...).
    La riga contiene solo identificativi, mai segreti.
    #>
    param(
        [Parameter(Mandatory)][string]$Kind,
        [Parameter(Mandatory)][string]$Value,
        [string]$Label,
        [string]$ResourceGroup,
        [string]$Type,
        [string]$Location,
        [string]$Details
    )

    if ([string]::IsNullOrWhiteSpace($Label)) { $Label = ($Value -split '/')[-1] }
    # Stesso formato dei dettagli del browse: "<resource group> · <tipo> · <region>"; per un resource group, la location.
    $details = if ($PSBoundParameters.ContainsKey('Details')) { $Details } elseif ($Kind -eq 'azureResourceGroup') { $Location } else { "$ResourceGroup · $Type · $Location" }
    $json = [ordered]@{ kind = $Kind; label = $Label; value = $Value; details = $details } | ConvertTo-Json -Compress -EscapeHandling EscapeNonAscii
    Write-Host "__AZURE_IOT_SHIPYARD_RESOURCE__$json"
}

function Initialize-ShipyardResourceGroup {
    <#
    Seleziona un resource group esistente oppure lo crea se manca (idempotente).
    Un resource group esistente non viene modificato: ne' location ne' tag.
    La location serve solo alla creazione.
    #>
    param(
        [Parameter(Mandatory)][string]$Name,
        [string]$Location,
        [string]$Code
    )

    $exists = Invoke-AzNative -Arguments @('group', 'exists', '--name', $Name, '--output', 'tsv') -Quiet
    if ($exists.ExitCode -ne 0) { throw "Impossibile verificare il resource group '$Name': $($exists.Text)" }
    if ($exists.Text.Trim() -ne 'true') {
        if ([string]::IsNullOrWhiteSpace($Location)) {
            throw "Il resource group '$Name' non esiste e per crearlo serve una region (progetto o operazione)."
        }
        $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME -Optional
        $environment = try { Get-ShipyardEnvironmentName } catch { '' }
        $tags = Get-ShipyardTags $project $environment $Location '' $Code
        Invoke-Az group create --name $Name --location $Location --tags @tags
    }
    else { Write-Host "Resource group $Name esistente: riuso." -ForegroundColor Green }

    $info = Invoke-AzNative -Arguments @('group', 'show', '--name', $Name, '--query', '{id:id,location:location}', '--output', 'json') -Quiet
    if ($info.ExitCode -eq 0) {
        $group = $info.Text | ConvertFrom-Json
        Write-ShipyardResource -Kind azureResourceGroup -Value $Name -Label $Name -Location $group.location
    }
}

function Get-ShipyardTags {
    <#
    Tag standard delle risorse create: project, module (ruolo della risorsa: hub, dps, adr...), code (VNet o VM), environment, region, managedBy.
    I tag sono l'informazione completa; il nome e' solo una comodita'. I valori vuoti sono omessi (nessun ambiente, resource group senza modulo).
    La stessa convenzione e' usata dall'app per dedurre le risorse del progetto (operazione Browse 'Tagged').
    #>
    param([string]$Project, [string]$Environment, [string]$Region, [string]$Module, [string]$Code)
    $tags = @("project=$Project")
    if (-not [string]::IsNullOrWhiteSpace($Module)) { $tags += "module=$Module" }
    # code: secondo livello di una VNet o di una VM del progetto (ogni VNet e ogni VM ha il suo resource group, che porta lo stesso codice).
    if (-not [string]::IsNullOrWhiteSpace($Code)) { $tags += "code=$((ConvertTo-ShipyardNamePart $Code))" }
    if (-not [string]::IsNullOrWhiteSpace($Environment)) { $tags += "environment=$Environment" }
    if (-not [string]::IsNullOrWhiteSpace($Region)) { $tags += "region=$(($Region -replace '\s', '').ToLowerInvariant())" }
    $tags += 'managedBy=AzureIoTShipyard'
    return $tags
}

function ConvertTo-ShipyardTagTable {
    <# "k=v" -> hashtable, per i body ARM REST che portano i tag nel JSON. #>
    param([Parameter(Mandatory)][string[]]$Tags)
    $table = [ordered]@{}
    foreach ($tag in $Tags) { $i = $tag.IndexOf('='); if ($i -gt 0) { $table[$tag.Substring(0, $i)] = $tag.Substring($i + 1) } }
    return $table
}

function Get-ShipyardEnvironmentName {
    <# Risolve dev/test/stage/prod, la chiave esplicita del profilo custom, oppure '' per "none" (nessun ambiente: niente token nel nome e niente tag). #>
    $environment = (Get-ShipyardValue SHIPYARD_ENVIRONMENT).Trim().ToLowerInvariant()
    if ($environment -notin @('dev', 'test', 'stage', 'prod', 'custom', 'none')) {
        throw "Ambiente '$environment' non valido. Valori: dev, test, stage, prod, custom, none."
    }
    if ($environment -eq 'none') { return '' }
    if ($environment -ne 'custom') { return $environment }

    $key = Get-ShipyardValue SHIPYARD_ENVIRONMENT_KEY
    return ConvertTo-ShipyardNamePart $key
}

function Get-ShipyardCertificateDirectory {
    # Crea una directory immutabile per tentativo. Il timestamp evita rotazioni
    # o sovrascritture involontarie di chiavi private precedenti.
    param([Parameter(Mandatory)][string]$DeviceId)

    $configurationRoot = Get-ShipyardValue AZURE_IOT_SHIPYARD_CONFIG_PATH
    $safeDeviceId = $DeviceId -replace '[^A-Za-z0-9._-]', '_'
    $timestamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')
    $directory = Join-Path $configurationRoot (Join-Path 'certificates' (Join-Path $safeDeviceId $timestamp))
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    return $directory
}

function Write-ShipyardPemFile {
    # Serializza DER/PKCS#8 in PEM senza dipendere da OpenSSL sul nodo Windows.
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Label,
        [Parameter(Mandatory)][byte[]]$Bytes
    )

    $base64 = [Convert]::ToBase64String($Bytes, [Base64FormattingOptions]::InsertLineBreaks)
    $content = "-----BEGIN $Label-----`n$($base64 -replace "`r`n", "`n")`n-----END $Label-----`n"
    [IO.File]::WriteAllText($Path, $content, [Text.UTF8Encoding]::new($false))
}

function New-ShipyardCertificateSigningRequest {
    # ADR certificate management richiede ECDSA P-384, SHA-384 e CN identico
    # al registration ID; la private key viene esportata solo localmente.
    param(
        [Parameter(Mandatory)][string]$DeviceId,
        [Parameter(Mandatory)][string]$OutputDirectory
    )

    $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
    $key = [Security.Cryptography.ECDsa]::Create($curve)
    try {
        $subject = [Security.Cryptography.X509Certificates.X500DistinguishedName]::new("CN=$DeviceId")
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            $subject, $key, [Security.Cryptography.HashAlgorithmName]::SHA384
        )
        $keyPath = Join-Path $OutputDirectory 'device-private-key.pem'
        $csrPath = Join-Path $OutputDirectory 'device.csr.pem'
        Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
        Write-ShipyardPemFile -Path $csrPath -Label 'CERTIFICATE REQUEST' -Bytes $request.CreateSigningRequest()
        return [pscustomobject]@{ KeyPath = $keyPath; CsrPath = $csrPath }
    }
    finally { $key.Dispose() }
}

function New-ShipyardSelfSignedCertificate {
    # Produce materiale per auth x509_thumbprint. IoT Hub ricevera soltanto
    # l'impronta; certificato e private key restano nella configuration root.
    param(
        [Parameter(Mandatory)][string]$DeviceId,
        [Parameter(Mandatory)][string]$OutputDirectory,
        [Parameter(Mandatory)][int]$ValidDays
    )

    if ($ValidDays -lt 1) { throw 'La validita del certificato deve essere di almeno un giorno.' }
    $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
    $key = [Security.Cryptography.ECDsa]::Create($curve)
    try {
        $subject = [Security.Cryptography.X509Certificates.X500DistinguishedName]::new("CN=$DeviceId")
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            $subject, $key, [Security.Cryptography.HashAlgorithmName]::SHA384
        )
        $certificate = $request.CreateSelfSigned(
            [DateTimeOffset]::UtcNow.AddMinutes(-5),
            [DateTimeOffset]::UtcNow.AddDays($ValidDays)
        )
        try {
            $keyPath = Join-Path $OutputDirectory 'device-private-key.pem'
            $certificatePath = Join-Path $OutputDirectory 'device-certificate.pem'
            Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
            Write-ShipyardPemFile -Path $certificatePath -Label 'CERTIFICATE' -Bytes $certificate.Export(
                [Security.Cryptography.X509Certificates.X509ContentType]::Cert
            )
            return [pscustomobject]@{
                KeyPath = $keyPath
                CertificatePath = $certificatePath
                Thumbprint = $certificate.Thumbprint
            }
        }
        finally { $certificate.Dispose() }
    }
    finally { $key.Dispose() }
}

function Get-ShipyardBootstrapCaDirectory {
    # La CA di bootstrap e' una sola per progetto: il suo certificato va sul
    # gruppo DPS, la chiave firma i certificati di bootstrap dei device.
    $configurationRoot = Get-ShipyardValue AZURE_IOT_SHIPYARD_CONFIG_PATH
    $directory = Join-Path $configurationRoot (Join-Path 'certificates' '_bootstrap-ca')
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    return $directory
}

function Get-ShipyardBootstrapCa {
    # Restituisce la CA di bootstrap, creandola se manca (ECC P-384, SHA-384).
    # Una CA esistente non viene mai rigenerata: le sue firme sono gia' sul gruppo DPS.
    param([int]$ValidDays = 1825)

    $directory = Get-ShipyardBootstrapCaDirectory
    $certificatePath = Join-Path $directory 'bootstrap-ca.pem'
    $keyPath = Join-Path $directory 'bootstrap-ca-private-key.pem'
    $created = $false
    if (-not ([IO.File]::Exists($certificatePath) -and [IO.File]::Exists($keyPath))) {
        if ([IO.File]::Exists($certificatePath) -or [IO.File]::Exists($keyPath)) {
            throw "CA di bootstrap incompleta in '$directory': servono sia bootstrap-ca.pem sia bootstrap-ca-private-key.pem. Ripristinare la coppia o spostare entrambi i file altrove."
        }
        $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
        $key = [Security.Cryptography.ECDsa]::Create($curve)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                [Security.Cryptography.X509Certificates.X500DistinguishedName]::new('CN=Shipyard Bootstrap CA'),
                $key, [Security.Cryptography.HashAlgorithmName]::SHA384
            )
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign -bor [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::CrlSign, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($request.PublicKey, $false))
            $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays($ValidDays))
            try {
                Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
                Write-ShipyardPemFile -Path $certificatePath -Label 'CERTIFICATE' -Bytes $certificate.RawData
                $created = $true
            }
            finally { $certificate.Dispose() }
        }
        finally { $key.Dispose() }
    }
    return [pscustomobject]@{ CertificatePath = $certificatePath; KeyPath = $keyPath; Created = $created }
}

function New-ShipyardBootstrapDeviceCertificate {
    # Certificato di bootstrap del device (client auth, CN = registration ID),
    # firmato dalla CA di bootstrap. Serve solo a presentarsi a DPS: il certificato
    # operativo arriva poi dalla CA ADR tramite CSR.
    param(
        [Parameter(Mandatory)][string]$DeviceId,
        [Parameter(Mandatory)][string]$OutputDirectory,
        [int]$ValidDays = 30
    )

    $ca = Get-ShipyardBootstrapCa
    $issuer = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem(
        [IO.File]::ReadAllText($ca.CertificatePath), [IO.File]::ReadAllText($ca.KeyPath))
    try {
        if ([DateTime]::UtcNow.AddDays($ValidDays) -gt $issuer.NotAfter.ToUniversalTime()) {
            throw "La CA di bootstrap scade il $($issuer.NotAfter.ToString('yyyy-MM-dd')): troppo presto per un certificato di $ValidDays giorni."
        }
        $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
        $key = [Security.Cryptography.ECDsa]::Create($curve)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                [Security.Cryptography.X509Certificates.X500DistinguishedName]::new("CN=$DeviceId"),
                $key, [Security.Cryptography.HashAlgorithmName]::SHA384
            )
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
            $usages = [Security.Cryptography.OidCollection]::new()
            [void]$usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.2'))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $false))
            $serial = [byte[]]::new(16)
            [Security.Cryptography.RandomNumberGenerator]::Fill($serial)
            $serial[0] = $serial[0] -band 0x7F
            $certificate = $request.Create(
                $issuer, [DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays($ValidDays), $serial)
            try {
                $keyPath = Join-Path $OutputDirectory 'bootstrap-private-key.pem'
                $certificatePath = Join-Path $OutputDirectory 'bootstrap-certificate.pem'
                Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
                Write-ShipyardPemFile -Path $certificatePath -Label 'CERTIFICATE' -Bytes $certificate.RawData
                # DPS valida un gruppo con certificato CA/intermedio solo se il device presenta la catena
                # (leaf + CA): il file di catena e' quello da passare a --certificate-file-path.
                $chainPath = Join-Path $OutputDirectory 'bootstrap-chain.pem'
                [IO.File]::WriteAllText($chainPath, [IO.File]::ReadAllText($certificatePath) + [IO.File]::ReadAllText($ca.CertificatePath), [Text.UTF8Encoding]::new($false))
                return [pscustomobject]@{ KeyPath = $keyPath; CertificatePath = $certificatePath; ChainPath = $chainPath; Thumbprint = $certificate.Thumbprint }
            }
            finally { $certificate.Dispose() }
        }
        finally { $key.Dispose() }
    }
    finally { $issuer.Dispose() }
}

function Get-ShipyardClassicCa {
    # CA self-signed del progetto per la modalita' DPS classico (senza ADR), ECC P-384, SHA-384.
    # Cartella distinta da _bootstrap-ca: quella CA appartiene al flusso ADR e non va riusata,
    # perche' lo stesso certificato non deve stare in due enrollment group.
    # Una CA esistente non viene mai rigenerata: e' gia' registrata su DPS.
    param([int]$ValidDays = 1825)

    $configurationRoot = Get-ShipyardValue AZURE_IOT_SHIPYARD_CONFIG_PATH
    $directory = Join-Path $configurationRoot (Join-Path 'certificates' '_classic-ca')
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $certificatePath = Join-Path $directory 'classic-ca.pem'
    $keyPath = Join-Path $directory 'classic-ca-private-key.pem'
    $created = $false
    if (-not ([IO.File]::Exists($certificatePath) -and [IO.File]::Exists($keyPath))) {
        if ([IO.File]::Exists($certificatePath) -or [IO.File]::Exists($keyPath)) {
            throw "CA classica incompleta in '$directory': servono sia classic-ca.pem sia classic-ca-private-key.pem. Ripristinare la coppia o spostare entrambi i file altrove."
        }
        $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
        $key = [Security.Cryptography.ECDsa]::Create($curve)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                [Security.Cryptography.X509Certificates.X500DistinguishedName]::new('CN=Shipyard Classic CA'),
                $key, [Security.Cryptography.HashAlgorithmName]::SHA384
            )
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign -bor [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::CrlSign, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($request.PublicKey, $false))
            $certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays($ValidDays))
            try {
                Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
                Write-ShipyardPemFile -Path $certificatePath -Label 'CERTIFICATE' -Bytes $certificate.RawData
                $created = $true
            }
            finally { $certificate.Dispose() }
        }
        finally { $key.Dispose() }
    }
    return [pscustomobject]@{ Directory = $directory; CertificatePath = $certificatePath; KeyPath = $keyPath; Created = $created }
}

function New-ShipyardClassicLeafCertificate {
    # Certificato leaf del device per il DPS classico: CN = registration ID, client auth,
    # firmato dalla CA classica. Vale sia per DPS sia per lo hub (nessun certificato di bootstrap).
    param(
        [Parameter(Mandatory)][string]$DeviceId,
        [Parameter(Mandatory)][string]$OutputDirectory,
        [int]$ValidDays = 90
    )

    $ca = Get-ShipyardClassicCa
    $issuer = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem(
        [IO.File]::ReadAllText($ca.CertificatePath), [IO.File]::ReadAllText($ca.KeyPath))
    try {
        if ([DateTime]::UtcNow.AddDays($ValidDays) -gt $issuer.NotAfter.ToUniversalTime()) {
            throw "La CA classica scade il $($issuer.NotAfter.ToString('yyyy-MM-dd')): troppo presto per un certificato di $ValidDays giorni."
        }
        $curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384')
        $key = [Security.Cryptography.ECDsa]::Create($curve)
        try {
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
                [Security.Cryptography.X509Certificates.X500DistinguishedName]::new("CN=$DeviceId"),
                $key, [Security.Cryptography.HashAlgorithmName]::SHA384
            )
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
            $usages = [Security.Cryptography.OidCollection]::new()
            [void]$usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.2'))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $false))
            $serial = [byte[]]::new(16)
            [Security.Cryptography.RandomNumberGenerator]::Fill($serial)
            $serial[0] = $serial[0] -band 0x7F
            $certificate = $request.Create(
                $issuer, [DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays($ValidDays), $serial)
            try {
                $keyPath = Join-Path $OutputDirectory 'device-private-key.pem'
                $certificatePath = Join-Path $OutputDirectory 'device-certificate.pem'
                Write-ShipyardPemFile -Path $keyPath -Label 'PRIVATE KEY' -Bytes $key.ExportPkcs8PrivateKey()
                Write-ShipyardPemFile -Path $certificatePath -Label 'CERTIFICATE' -Bytes $certificate.RawData
                # Come per il bootstrap ADR: DPS vuole la catena (leaf + CA) quando il gruppo ha un certificato CA.
                $chainPath = Join-Path $OutputDirectory 'device-chain.pem'
                [IO.File]::WriteAllText($chainPath, [IO.File]::ReadAllText($certificatePath) + [IO.File]::ReadAllText($ca.CertificatePath), [Text.UTF8Encoding]::new($false))
                return [pscustomobject]@{ KeyPath = $keyPath; CertificatePath = $certificatePath; ChainPath = $chainPath; Thumbprint = $certificate.Thumbprint; NotAfter = $certificate.NotAfter }
            }
            finally { $certificate.Dispose() }
        }
        finally { $key.Dispose() }
    }
    finally { $issuer.Dispose() }
}

function New-ShipyardVerificationCertificate {
    # Proof of possession: certificato con CN = codice di verifica, firmato dalla CA.
    # La chiave della richiesta e' dello stesso tipo della CA (RSA o ECC), altrimenti .NET non firma.
    param(
        [Parameter(Mandatory)][string]$CaCertificatePath,
        [Parameter(Mandatory)][string]$CaKeyPath,
        [Parameter(Mandatory)][string]$VerificationCode,
        [Parameter(Mandatory)][string]$OutputPath
    )

    $issuer = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem(
        [IO.File]::ReadAllText($CaCertificatePath), [IO.File]::ReadAllText($CaKeyPath))
    try {
        $subject = [Security.Cryptography.X509Certificates.X500DistinguishedName]::new("CN=$VerificationCode")
        if ($null -ne [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($issuer)) {
            $key = [Security.Cryptography.RSA]::Create(2048)
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new($subject, $key, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        }
        else {
            $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP384'))
            $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new($subject, $key, [Security.Cryptography.HashAlgorithmName]::SHA384)
        }
        try {
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
            $serial = [byte[]]::new(16)
            [Security.Cryptography.RandomNumberGenerator]::Fill($serial)
            $serial[0] = $serial[0] -band 0x7F
            # Validita' breve: serve una sola volta e non contiene nessuna chiave da proteggere.
            $certificate = $request.Create($issuer, [DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays(2), $serial)
            try { Write-ShipyardPemFile -Path $OutputPath -Label 'CERTIFICATE' -Bytes $certificate.RawData }
            finally { $certificate.Dispose() }
        }
        finally { $key.Dispose() }
    }
    finally { $issuer.Dispose() }
}

function Register-ShipyardDpsCaCertificate {
    # Carica la CA su DPS e ne completa la proof of possession: un enrollment group accetta i device solo
    # se riferisce una CA verificata (--root-ca-name). Con --certificate-path DPS tratta la CA come
    # certificato intermedio e rifiuta la registrazione con 401002 Invalid certificate (provato contro
    # Azure il 2026-11-10: con la CA verificata la registrazione riesce, con o senza catena).
    # Idempotente: una CA gia' verificata con lo stesso thumbprint non viene toccata.
    param(
        [Parameter(Mandatory)][string]$DpsName,
        [Parameter(Mandatory)][string]$ResourceGroup,
        [Parameter(Mandatory)][string]$CertificateName,
        [Parameter(Mandatory)][string]$CaCertificatePath,
        [Parameter(Mandatory)][string]$CaKeyPath
    )

    $local = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($CaCertificatePath))
    try { $localThumbprint = $local.Thumbprint } finally { $local.Dispose() }

    $show = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'certificate', 'show', '--dps-name', $DpsName, '--resource-group', $ResourceGroup,
        '--certificate-name', $CertificateName, '--query', '{thumbprint:properties.thumbprint,verified:properties.isVerified}', '--output', 'json'
    ) -Quiet
    if ($show.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($show.Text)) {
        $existing = $show.Text | ConvertFrom-Json
        if (-not [string]::Equals([string]$existing.thumbprint, $localThumbprint, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Il certificato '$CertificateName' su DPS '$DpsName' non corrisponde alla CA locale (thumbprint DPS $($existing.thumbprint), locale $localThumbprint). Eliminarlo da DPS (az iot dps certificate delete --dps-name $DpsName --resource-group $ResourceGroup --certificate-name $CertificateName --etag <etag>) e rieseguire lo step."
        }
        if ([string]$existing.verified -eq 'True') {
            Write-Host "CA '$CertificateName' gia' caricata e verificata su DPS." -ForegroundColor Green
            return
        }
    }
    else {
        Write-Host "Carico la CA '$CertificateName' su DPS '$DpsName'..." -ForegroundColor Cyan
        Invoke-Az iot dps certificate create --dps-name $DpsName --resource-group $ResourceGroup --certificate-name $CertificateName --path $CaCertificatePath -o none
    }

    function Get-Etag {
        $etag = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'certificate', 'show', '--dps-name', $DpsName, '--resource-group', $ResourceGroup,
            '--certificate-name', $CertificateName, '--query', 'etag', '--output', 'tsv'
        ) -Quiet
        if ($etag.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($etag.Text)) { throw "Etag del certificato '$CertificateName' non leggibile." }
        return $etag.Text.Trim()
    }

    Write-Host "Proof of possession della CA '$CertificateName'..." -ForegroundColor Cyan
    $codeResult = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'certificate', 'generate-verification-code', '--dps-name', $DpsName, '--resource-group', $ResourceGroup,
        '--certificate-name', $CertificateName, '--etag', (Get-Etag), '--query', 'properties.verificationCode', '--output', 'tsv'
    ) -Quiet
    # Solo l'ultima riga alfanumerica: un eventuale avviso della CLI non deve finire nel CN del certificato di verifica.
    $code = @($codeResult.Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^[0-9A-Za-z]+$' }) | Select-Object -Last 1
    if ($codeResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($code)) { throw "Codice di verifica non ricevuto da DPS: $($codeResult.Text.Trim())" }

    $verificationPath = Join-Path (Split-Path -Parent $CaCertificatePath) 'dps-verification-certificate.pem'
    New-ShipyardVerificationCertificate -CaCertificatePath $CaCertificatePath -CaKeyPath $CaKeyPath -VerificationCode $code -OutputPath $verificationPath
    Invoke-Az iot dps certificate verify --dps-name $DpsName --resource-group $ResourceGroup --certificate-name $CertificateName --path $verificationPath --etag (Get-Etag) -o none
    Write-Host "CA '$CertificateName' verificata su DPS." -ForegroundColor Green
}

function Set-ShipyardHubProvisioning {
    # Il tag 'provisioning' (direct | dps | adr) sull'IoT Hub dice come i device arrivano allo hub:
    # lo step Device lo legge per scegliere il flusso senza chiedere nulla all'utente.
    param(
        [Parameter(Mandatory)][string]$HubName,
        [Parameter(Mandatory)][string]$ResourceGroup,
        [Parameter(Mandatory)][ValidateSet('direct', 'dps', 'adr')][string]$Mode
    )

    $hub = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'show', '--name', $HubName, '--resource-group', $ResourceGroup, '--query', 'id', '--output', 'tsv'
    ) -Quiet
    if ($hub.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($hub.Text)) { throw "IoT Hub '$HubName' non trovato." }
    Invoke-Az tag update --resource-id $hub.Text.Trim() --operation Merge --tags "provisioning=$Mode" -o none
}

function Get-ShipyardIotHubMode {
    # Modalita' dello hub: prima il tag 'provisioning'; se manca (hub creato prima) si deduce
    # in sola lettura dai collegamenti: link ADR dello hub, poi DPS che lo elenca, altrimenti solo hub.
    param([Parameter(Mandatory)][string]$HubName, [Parameter(Mandatory)][string]$ResourceGroup)

    $hub = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'show', '--name', $HubName, '--resource-group', $ResourceGroup,
        '--query', '{id:id,host:properties.hostName,mode:tags.provisioning}', '--output', 'json'
    ) -Quiet
    if ($hub.ExitCode -ne 0) { throw "IoT Hub '$HubName' non trovato nel resource group '$ResourceGroup'." }
    $info = $hub.Text | ConvertFrom-Json
    if ($info.mode -in @('direct', 'dps', 'adr')) { return [pscustomobject]@{ Mode = $info.mode; Source = 'tag' } }

    $namespaces = Invoke-AzNative -Arguments @(
        'resource', 'list', '--resource-type', 'Microsoft.DeviceRegistry/namespaces',
        '--query', '[].{n:name,g:resourceGroup}', '--output', 'json'
    ) -Quiet
    if ($namespaces.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($namespaces.Text)) {
        foreach ($ns in @($namespaces.Text | ConvertFrom-Json)) {
            $links = Invoke-AzNative -Arguments @(
                'iot', 'adr', 'ns', 'link', 'hub', 'list', '--namespace', $ns.n, '--resource-group', $ns.g,
                '--query', '[].resourceId', '--output', 'tsv'
            ) -Quiet
            if ($links.ExitCode -eq 0 -and $links.Text -match [regex]::Escape($info.id)) {
                return [pscustomobject]@{ Mode = 'adr'; Source = 'detected' }
            }
        }
    }
    $dps = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'list', '--resource-group', $ResourceGroup, '--query', '[].properties.iotHubs[].name', '--output', 'tsv'
    ) -Quiet
    if ($dps.ExitCode -eq 0 -and $dps.Text -match [regex]::Escape($info.host)) {
        return [pscustomobject]@{ Mode = 'dps'; Source = 'detected' }
    }
    return [pscustomobject]@{ Mode = 'direct'; Source = 'detected' }
}

function Get-ShipyardCertificateThumbprint {
    # Uniforma PEM, DER e contenitori PFX/P12 in una X509Certificate2 temporanea.
    param(
        [Parameter(Mandatory)][string]$Path,
        [string]$Password
    )

    $resolvedPath = [IO.Path]::GetFullPath($Path)
    if (-not [IO.File]::Exists($resolvedPath)) { throw "Certificato non trovato: $resolvedPath" }
    $extension = [IO.Path]::GetExtension($resolvedPath)
    $certificate = if ($extension -in @('.pfx', '.p12')) {
        [Security.Cryptography.X509Certificates.X509Certificate2]::new($resolvedPath, $Password)
    }
    elseif ($extension -eq '.pem') {
        [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($resolvedPath))
    }
    else {
        [Security.Cryptography.X509Certificates.X509Certificate2]::new($resolvedPath)
    }
    try { return $certificate.Thumbprint }
    finally { $certificate.Dispose() }
}

function Write-ShipyardGuide {
    # Gli script autonomi mostrano la guida; la console la sopprime perché l'ha
    # già presentata prima dei prompt.
    param(
        [Parameter(Mandatory)][string]$Title,
        [Parameter(Mandatory)][string[]]$Lines
    )

    if ([Environment]::GetEnvironmentVariable('SHIPYARD_SUPPRESS_SCRIPT_GUIDE') -eq '1') { return }

    Write-Host ''
    Write-Host "--- GUIDA | $Title ---" -ForegroundColor Cyan
    foreach ($line in $Lines) {
        Write-Host "  $line" -ForegroundColor DarkCyan
    }
    Write-Host '------------------------------' -ForegroundColor Cyan
    Write-Host ''
}

function Invoke-AzNative {
    # Esegue az senza usare una shell intermedia e restituisce sempre testo ed
    # exit code, lasciando al chiamante la semantica dell'errore.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [switch]$Quiet
    )

    $effectiveArguments = @($Arguments)
    if ($Quiet -and $effectiveArguments -notcontains '--only-show-errors') {
        # Le estensioni preview scrivono avvisi sullo stesso stream catturato
        # dei valori --output tsv. Senza questa opzione un warning puo essere
        # scambiato per un resource ID, un tipo o uno stato di provisioning.
        $effectiveArguments += '--only-show-errors'
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $exitCode = -1
    $hasNativePreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    if ($hasNativePreference) { $previousNativePreference = $PSNativeCommandUseErrorActionPreference }
    try {
        if ($hasNativePreference) { $PSNativeCommandUseErrorActionPreference = $false }
        & az @effectiveArguments 2>&1 | ForEach-Object {
            $line = $_.ToString()
            $lines.Add($line)
            if (-not $Quiet) { Write-Host $line }
        }
        $exitCode = $LASTEXITCODE
    }
    finally {
        if ($hasNativePreference) { $PSNativeCommandUseErrorActionPreference = $previousNativePreference }
    }

    return [pscustomobject]@{
        ExitCode = $exitCode
        Text = [string]::Join([Environment]::NewLine, $lines)
    }
}

function Get-ShipyardClusterProgress {
    # Riga di stato sintetica del cluster (dal kubeconfig di Windows): pod pronti / totali e namespace con pod non ancora pronti.
    # Solo informativa: un kubectl che fallisce non deve interrompere lo step.
    $rows = try { & kubectl get pods -A --no-headers 2>$null } catch { $null }
    if (-not $rows) { return 'cluster non raggiungibile da kubectl (la distribuzione WSL e'' accesa?)' }
    $total = 0; $ready = 0; $pending = @{}
    foreach ($row in @($rows)) {
        $cols = -split $row
        if ($cols.Count -lt 4) { continue }
        $total++
        $parts = $cols[2] -split '/'
        if (($cols[3] -eq 'Running' -and $parts[0] -eq $parts[1]) -or $cols[3] -eq 'Completed') { $ready++ }
        else { $pending[$cols[0]] = 1 + [int]$pending[$cols[0]] }
    }
    $line = "pod pronti $ready/$total"
    if ($pending.Count) { $line += ' - in avvio: ' + (($pending.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)($($_.Value))" }) -join ', ') }
    return $line
}

function Invoke-AzWithClusterProgress {
    # Per i comandi lunghi sul cluster (az iot ops init/create): --no-progress e' obbligatorio con l'output rediretto (vedi step 13
    # di azure-aio), quindi l'avanzamento lo mostra Shipyard: az gira in un processo separato e ogni $IntervalSeconds si stampano
    # le nuove righe di az e lo stato dei pod del cluster. Se fallisce per una richiesta MFA si ripete con Invoke-Az, che la gestisce.
    param([Parameter(Mandatory)][string[]]$Arguments, [int]$IntervalSeconds = 30)
    # Si avvia direttamente il python.exe di Azure CLI come fa az.cmd: passando da cmd.exe argomenti come 'length(@)' si rompono.
    $az = (Get-Command az -ErrorAction Stop).Source
    $python = Join-Path (Split-Path (Split-Path $az)) 'python.exe'
    $prefix = @()
    if (Test-Path $python) { $prefix = @('-IBm', 'azure.cli'); $az = $python }
    $quoted = @($prefix + $Arguments) | ForEach-Object { if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }
    $outFile = [IO.Path]::GetTempFileName(); $errFile = [IO.Path]::GetTempFileName()
    Write-Host "az $($Arguments -join ' ')" -ForegroundColor DarkGray
    Write-Host "Avanzamento ogni $IntervalSeconds s (stato dei pod del cluster)." -ForegroundColor DarkGray
    $printed = @{ $outFile = 0; $errFile = 0 }
    $flush = {
        foreach ($file in @($outFile, $errFile)) {
            $stream = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite')
            try { $all = ([IO.StreamReader]::new($stream)).ReadToEnd() } finally { $stream.Dispose() }
            $lines = @($all -split "`r?`n" | Where-Object { $_ -ne '' })
            for ($i = $printed[$file]; $i -lt $lines.Count; $i++) { Write-Host $lines[$i] }
            $printed[$file] = $lines.Count
        }
    }
    try {
        $process = Start-Process -FilePath $az -ArgumentList $quoted -NoNewWindow -PassThru -RedirectStandardOutput $outFile -RedirectStandardError $errFile
        $null = $process.Handle  # Windows PowerShell: senza handle ExitCode resta vuoto.
        $started = Get-Date
        while (-not $process.WaitForExit($IntervalSeconds * 1000)) {
            & $flush
            $elapsed = (Get-Date) - $started
            Write-Host ("[{0:mm\:ss}] {1}" -f $elapsed, (Get-ShipyardClusterProgress)) -ForegroundColor Cyan
        }
        $process.WaitForExit()
        & $flush
        Write-Host ("[{0:mm\:ss}] {1}" -f ((Get-Date) - $started), (Get-ShipyardClusterProgress)) -ForegroundColor Cyan
        if ($process.ExitCode -eq 0) { return }
        $text = (Get-Content $outFile, $errFile -Raw -ErrorAction SilentlyContinue) -join "`n"
        if (Get-AzClaimsChallenge -Text $text) { Invoke-Az @Arguments; return }
        throw "Azure CLI ha restituito exit code $($process.ExitCode)."
    }
    finally { Remove-Item $outFile, $errFile -Force -ErrorAction SilentlyContinue }
}

function Assert-ShipyardAioRegion {
    # L'estensione microsoft.iotoperations si installa nella regione del cluster Arc e non esiste ovunque (es. uksouth):
    # 'az iot ops create' fallirebbe solo alla fine con ExtensionTypeRegistrationGetFailed. Si controlla prima, sulle regioni
    # dichiarate dal provider Microsoft.IoTOperations (nomi visualizzati, es. 'West Europe' -> westeurope).
    # Con -Distro si usa az in WSL (procedura Azure Kubernetes), altrimenti az di Windows. Se la lista non e' leggibile: solo avviso.
    param([Parameter(Mandatory)][string]$Region, [string]$Distro)
    $arguments = @('provider', 'show', '-n', 'Microsoft.IoTOperations', '--query', "resourceTypes[?resourceType=='instances'].locations[]", '--output', 'tsv', '--only-show-errors')
    if ($Distro) {
        $command = 'az ' + (($arguments | ForEach-Object { ConvertTo-BashSingleQuoted $_ }) -join ' ')
        $result = Invoke-WslBashCaptured -Distro $Distro -Command $command
    }
    else { $result = Invoke-AzNative -Arguments $arguments -Quiet }
    $locations = @(if ($result.ExitCode -eq 0) { $result.Text -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { ($_ -replace '\s', '').ToLowerInvariant() } })
    if (-not $locations) { Write-Host "Impossibile leggere le regioni di Azure IoT Operations: controllo della regione '$Region' saltato." -ForegroundColor Yellow; return }
    if ($locations -notcontains $Region.ToLowerInvariant()) {
        throw "Azure IoT Operations non e' disponibile nella regione '$Region' (regione del cluster Arc). Regioni supportate: $($locations -join ', '). Scegliere una di queste come regione del progetto."
    }
    Write-Host "Regione '$Region' supportata da Azure IoT Operations." -ForegroundColor Green
}

function Get-AzClaimsChallenge {
    # Estrae il token claims challenge stampato da Azure CLI in caso di CA/MFA.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text)
    $match = [regex]::Match(
        $Text,
        '(?is)--claims-challenge\s+["'']?(?<claims>eyJ[A-Za-z0-9_=-]+)["'']?'
    )
    if ($match.Success) { return $match.Groups['claims'].Value }
    return $null
}

function Get-AzContextField {
    # Lettura silenziosa e riutilizzabile di un campo del contesto Azure CLI.
    param([Parameter(Mandatory)][string]$Query)
    $result = Invoke-AzNative -Arguments @('account', 'show', '--query', $Query, '--output', 'tsv') -Quiet
    if ($result.ExitCode -ne 0) { return $null }
    return $result.Text.Trim()
}

function Ensure-AzCliExtension {
    # La versione è parte del contratto delle API preview: upgrade e verifica
    # sono atomici dal punto di vista dello step.
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$RequiredVersion,
        [switch]$AllowPreview
    )

    $installedResult = Invoke-AzNative -Arguments @(
        'extension', 'show', '--name', $Name, '--query', 'version', '--output', 'tsv'
    ) -Quiet
    $installedVersion = if ($installedResult.ExitCode -eq 0) { $installedResult.Text.Trim() } else { $null }
    $isCurrent = [string]::Equals($installedVersion, $RequiredVersion, [StringComparison]::OrdinalIgnoreCase)

    if ($isCurrent) {
        Write-Host "Estensione Azure CLI $Name $installedVersion pronta." -ForegroundColor Green
        return
    }

    $arguments = @(
        'extension', 'add',
        '--name', $Name,
        '--version', $RequiredVersion,
        '--upgrade',
        '--yes'
    )
    if ($AllowPreview) { $arguments += @('--allow-preview', 'true') }
    Write-Host "Installazione estensione Azure CLI $Name $RequiredVersion..." -ForegroundColor Cyan
    $updateResult = Invoke-AzNative -Arguments $arguments
    if ($updateResult.ExitCode -ne 0) { throw "Impossibile installare o aggiornare l'estensione Azure CLI $Name." }

    $verifiedResult = Invoke-AzNative -Arguments @(
        'extension', 'show', '--name', $Name, '--query', 'version', '--output', 'tsv'
    ) -Quiet
    $verifiedVersion = if ($verifiedResult.ExitCode -eq 0) { $verifiedResult.Text.Trim() } else { $null }
    if (-not [string]::Equals($verifiedVersion, $RequiredVersion, [StringComparison]::OrdinalIgnoreCase)) {
        throw "L'estensione $Name non corrisponde alla versione richiesta $RequiredVersion (installata: $verifiedVersion)."
    }
    Write-Host "Estensione Azure CLI $Name aggiornata alla versione $verifiedVersion." -ForegroundColor Green
}

function Invoke-Az {
    # Wrapper "umano": stampa il comando, valida l'exit code e gestisce un solo
    # rinnovo MFA. Non esegue logout, per non alterare altre sessioni dell'utente.
    [CmdletBinding(PositionalBinding = $false)]
    param(
        # PowerShell interpreta altrimenti "-o" come abbreviazione ambigua dei
        # parametri comuni -OutVariable e -OutBuffer. Lo catturiamo in modo
        # esplicito e lo inoltriamo ad Azure CLI nella forma estesa.
        [Alias('o')][string]$Output,
        [Parameter(ValueFromRemainingArguments)][string[]]$Arguments
    )
    if ($PSBoundParameters.ContainsKey('Output')) { $Arguments += @('--output', $Output) }
    Write-Host "az $($Arguments -join ' ')" -ForegroundColor DarkGray
    $result = Invoke-AzNative -Arguments $Arguments
    if ($result.ExitCode -eq 0) { return }

    $claimsChallenge = Get-AzClaimsChallenge -Text $result.Text
    if (-not $claimsChallenge) {
        throw "Azure CLI ha restituito exit code $($result.ExitCode)."
    }

    $tenantId = Get-AzContextField -Query tenantId
    $subscriptionId = Get-AzContextField -Query id
    if ([string]::IsNullOrWhiteSpace($tenantId)) {
        throw 'Conditional Access richiede una nuova autenticazione, ma Azure CLI non ha restituito il tenant corrente.'
    }

    Write-Host 'Conditional Access richiede MFA aggiuntiva. Rinnovo interattivo della sessione Azure CLI...' -ForegroundColor Yellow
    $loginArguments = @(
        'login',
        '--use-device-code',
        '--tenant', $tenantId,
        '--scope', 'https://management.core.windows.net//.default',
        '--claims-challenge', $claimsChallenge,
        '--allow-no-subscriptions',
        '--output', 'none'
    )
    $login = Invoke-AzNative -Arguments $loginArguments
    if ($login.ExitCode -ne 0) {
        throw 'Rinnovo MFA non riuscito. Eseguire az logout e ripetere la procedura per forzare una sessione pulita.'
    }

    if (-not [string]::IsNullOrWhiteSpace($subscriptionId)) {
        $setContext = Invoke-AzNative -Arguments @('account', 'set', '--subscription', $subscriptionId)
        if ($setContext.ExitCode -ne 0) { throw 'Autenticazione rinnovata, ma non e stato possibile ripristinare la subscription.' }
    }

    Write-Host 'MFA completata. Nuovo tentativo del comando...' -ForegroundColor Green
    $retry = Invoke-AzNative -Arguments $Arguments
    if ($retry.ExitCode -ne 0) { throw "Azure CLI ha restituito exit code $($retry.ExitCode) anche dopo il rinnovo MFA." }
}

function ConvertTo-WslEncodedCommand {
    # wsl.exe rilegge la riga di comando: doppi apici, spazi e '$' dentro il comando bash arrivano alterati (es. 'positional parameter cannot be found').
    # Il comando viaggia quindi in base64, solo caratteri sicuri, e bash lo decodifica ed esegue.
    param([Parameter(Mandatory)][string]$Command)
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($Command -replace "`r", '')))
    # Nessun doppio apice nella riga esterna (verrebbero rimossi da wsl.exe); process substitution: lo stdin resta libero per i comandi interattivi.
    return 'bash <(echo ' + $encoded + ' | base64 -d)'
}
function Invoke-WslBash {
    # Inoltra un comando bash alla distribuzione selezionata e propaga l'exit code.
    param(
        [Parameter(Mandatory)][string]$Distro,
        [Parameter(Mandatory)][string]$Command
    )
    Write-Host "wsl -d $Distro -- bash -lc <command>" -ForegroundColor DarkGray
    & wsl -d $Distro -- bash -lc (ConvertTo-WslEncodedCommand $Command)
    if ($LASTEXITCODE -ne 0) { throw "Il comando WSL ha restituito exit code $LASTEXITCODE." }
}

function Invoke-WslAz {
    # Costruisce un comando az in WSL applicando quoting bash a ogni argomento.
    [CmdletBinding(PositionalBinding = $false)]
    param(
        [Parameter(Mandatory)][string]$Distro,
        [Alias('o')][string]$Output,
        [Parameter(ValueFromRemainingArguments)][string[]]$Arguments
    )
    if ($PSBoundParameters.ContainsKey('Output')) { $Arguments += @('--output', $Output) }
    $command = 'az ' + (($Arguments | ForEach-Object { ConvertTo-BashSingleQuoted $_ }) -join ' ')
    $result = Invoke-WslBashCaptured -Distro $Distro -Command $command
    if ($result.ExitCode -eq 0) { return }

    # Come Invoke-Az per l'az di Windows: se Conditional Access chiede MFA aggiuntiva (claims challenge) rinnova la sessione
    # di WSL con device code, che non richiede un browser dentro WSL, e ripete il comando una sola volta.
    $claimsChallenge = Get-AzClaimsChallenge -Text $result.Text
    if (-not $claimsChallenge) { throw "Il comando WSL ha restituito exit code $($result.ExitCode)." }
    $tenantId = (Get-WslBashOutput -Distro $Distro -Command 'az account show --query tenantId --output tsv' | Out-String).Trim()
    $subscriptionId = (Get-WslBashOutput -Distro $Distro -Command 'az account show --query id --output tsv' | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($tenantId)) { throw 'Conditional Access richiede una nuova autenticazione, ma Azure CLI in WSL non ha restituito il tenant corrente.' }
    Write-Host 'Conditional Access richiede MFA aggiuntiva. Rinnovo la sessione Azure CLI in WSL (device code)...' -ForegroundColor Yellow
    $login = 'az login --use-device-code --tenant ' + (ConvertTo-BashSingleQuoted $tenantId) +
        ' --scope https://management.core.windows.net//.default --claims-challenge ' + (ConvertTo-BashSingleQuoted $claimsChallenge) +
        ' --allow-no-subscriptions --output none'
    Invoke-WslBash -Distro $Distro -Command $login
    if (-not [string]::IsNullOrWhiteSpace($subscriptionId)) {
        Invoke-WslBash -Distro $Distro -Command ('az account set --subscription ' + (ConvertTo-BashSingleQuoted $subscriptionId))
    }
    Write-Host 'MFA completata. Nuovo tentativo del comando...' -ForegroundColor Green
    Invoke-WslBash -Distro $Distro -Command $command
}

function Invoke-WslBashCaptured {
    # Esegue un comando in WSL mostrando l'output in tempo reale e restituendo anche testo ed exit code (stdout e stderr insieme).
    param(
        [Parameter(Mandatory)][string]$Distro,
        [Parameter(Mandatory)][string]$Command
    )
    Write-Host "wsl -d $Distro -- bash -lc <command>" -ForegroundColor DarkGray
    $lines = [System.Collections.Generic.List[string]]::new()
    $previousNativePreference = $PSNativeCommandUseErrorActionPreference
    try {
        # Con la preferenza attiva un exit code diverso da zero lancerebbe un'eccezione prima di poterlo leggere.
        $PSNativeCommandUseErrorActionPreference = $false
        & wsl -d $Distro -- bash -lc (ConvertTo-WslEncodedCommand $Command) 2>&1 | ForEach-Object {
            # Le righe di stderr arrivano come ErrorRecord: una riga vuota stamperebbe il nome del tipo di eccezione.
            $line = if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" }
            $lines.Add($line)
            Write-Host $line
        }
        $exitCode = $LASTEXITCODE
    }
    finally { $PSNativeCommandUseErrorActionPreference = $previousNativePreference }
    return [pscustomobject]@{ ExitCode = $exitCode; Text = ($lines -join "`n") }
}

function Get-WslBashOutput {
    # Variante di lettura: restituisce stdout e fallisce se bash non termina a zero.
    param(
        [Parameter(Mandatory)][string]$Distro,
        [Parameter(Mandatory)][string]$Command
    )
    $output = & wsl -d $Distro -- bash -lc (ConvertTo-WslEncodedCommand $Command)
    if ($LASTEXITCODE -ne 0) { throw "Il comando WSL ha restituito exit code $LASTEXITCODE." }
    return $output
}

function ConvertTo-BashSingleQuoted {
    # Il quoting single-quote impedisce espansione di variabili e sostituzioni
    # comando nel secondo interprete (bash dentro WSL).
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    $embeddedQuote = "'" + '"' + "'" + '"' + "'"
    return "'" + $Value.Replace("'", $embeddedQuote) + "'"
}

function Initialize-AzureContext {
    # Riusa una sessione valida nello stesso tenant; altrimenti richiede login.
    # account set è eseguito separatamente per evitare ambiguità di contesto.
    param(
        [Parameter(Mandatory)][string]$TenantId,
        [Parameter(Mandatory)][string]$SubscriptionId
    )
    # Senza sessione 'az account show' esce con codice 1: con $PSNativeCommandUseErrorActionPreference la chiamata diretta lancerebbe
    # un'eccezione invece di far partire il login, quindi si passa da Invoke-AzNative che restituisce l'exit code.
    $current = Invoke-AzNative -Arguments @('account', 'show', '--query', 'tenantId', '-o', 'tsv') -Quiet
    $currentTenant = if ($current.ExitCode -eq 0) { $current.Text.Trim() } else { $null }
    if ($current.ExitCode -ne 0 -or $currentTenant -ne $TenantId) {
        # Device code: il login nel browser (selezione account) non si completa su una VM Windows Server/RDP e blocca lo step.
        Write-Host 'Login Azure con device code: aprire la pagina indicata, inserire il codice e completare l''accesso.' -ForegroundColor Cyan
        Invoke-Az login --use-device-code --tenant $TenantId --allow-no-subscriptions -o none
    }
    else {
        Write-Host 'Sessione Azure esistente valida per il tenant selezionato.' -ForegroundColor Green
    }
    Invoke-Az account set --subscription $SubscriptionId
    Invoke-Az account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId, user:user.name}' -o table
}

function Register-AzureProviders {
    # La registrazione è idempotente: attende soltanto provider non Registered.
    param([Parameter(Mandatory)][string[]]$Providers)
    foreach ($provider in $Providers) {
        $show = Invoke-AzNative -Arguments @('provider', 'show', '--namespace', $provider, '--query', 'registrationState', '-o', 'tsv') -Quiet
        if ($show.ExitCode -ne 0) { throw "Impossibile leggere lo stato del provider ${provider}: $($show.Text)" }
        $state = $show.Text.Trim()
        if ($state -ne 'Registered') { Invoke-Az provider register --namespace $provider --wait }
        else { Write-Host "$provider e' gia registrato." }
    }
}

function Assert-AzureDeviceRegistryIotHubPreview {
    # Preflight conservativo della preview: regione supportata e metadati API.
    # I metadati possono essere in ritardo, quindi l'endpoint resta la verifica finale.
    param([Parameter(Mandatory)][string]$Region)

    $supported = [ordered]@{
        australiaeast = 'Australia East'
        japaneast = 'Japan East'
        centralus = 'Central US'
        uksouth = 'UK South'
    }
    $normalizedRegion = ($Region -replace '\s', '').ToLowerInvariant()
    if (-not $supported.Contains($normalizedRegion)) {
        $regionList = @($supported.Values) -join ', '
        throw "La regione '$Region' non supporta la preview Azure Device Registry + IoT Hub (CA, Hub/DPS link). Regioni supportate: $regionList. Modificare SHIPYARD_REGION e rieseguire la procedura. Documentazione: https://learn.microsoft.com/azure/iot/iot-device-registry-overview"
    }

    $metadata = Invoke-AzNative -Arguments @(
        'provider', 'show', '--namespace', 'Microsoft.DeviceRegistry',
        '--query', "resourceTypes[?resourceType=='namespaces'].apiVersions | [0]",
        '--output', 'json'
    ) -Quiet
    if ($metadata.ExitCode -ne 0) {
        throw 'Impossibile verificare le API namespace pubblicate da Microsoft.DeviceRegistry per la subscription corrente.'
    }

    $apiVersions = @($metadata.Text | ConvertFrom-Json)
    if ($apiVersions -notcontains '2026-11-01' -and $apiVersions -notcontains '2026-11-02-preview') {
        $available = if ($apiVersions.Count -gt 0) { [string]::Join(', ', $apiVersions) } else { 'nessuna' }
        Write-Warning "I metadati della subscription non elencano ancora le API della preview ADR + IoT Hub (2026-11-01/2026-11-02-preview). API namespace pubblicate: $available. La regione e' supportata: provo comunque l'endpoint preview, che fornira' la verifica definitiva."
    }

    Write-Host "Preview ADR + IoT Hub disponibile in $($supported[$normalizedRegion])." -ForegroundColor Green
}

function Show-ShipyardCurrentStepGuide {
    # Ricostruisce la scheda tutorial dal manifest e dallo StepId anche quando
    # procedure.ps1 viene avviato senza la console .NET.
    param([string]$CallerScriptPath)

    if ([string]::IsNullOrWhiteSpace($CallerScriptPath) -or -not [IO.File]::Exists($CallerScriptPath)) { return }
    $callerDirectory = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($CallerScriptPath))
    $implementationDirectory = $callerDirectory
    $manifestPath = Join-Path $implementationDirectory 'procedure.json'
    if (-not [IO.File]::Exists($manifestPath)) {
        $implementationDirectory = [IO.Directory]::GetParent($callerDirectory).FullName
        $manifestPath = Join-Path $implementationDirectory 'procedure.json'
    }
    if (-not [IO.File]::Exists($manifestPath)) { return }

    try {
        $manifest = Get-Content -Raw $manifestPath | ConvertFrom-Json
        $callerFullPath = [IO.Path]::GetFullPath($CallerScriptPath)
        $requestedStepId = [Environment]::GetEnvironmentVariable('SHIPYARD_STEP_ID')
        $step = $manifest.steps | Where-Object {
            $candidate = [IO.Path]::GetFullPath((Join-Path $implementationDirectory $_.script))
            [string]::Equals($candidate, $callerFullPath, [StringComparison]::OrdinalIgnoreCase) -and
                ([string]::IsNullOrWhiteSpace($requestedStepId) -or
                    [string]::Equals($_.id, $requestedStepId, [StringComparison]::OrdinalIgnoreCase))
        } | Select-Object -First 1
        if ($null -eq $step) { return }

        $lines = [System.Collections.Generic.List[string]]::new()
        if (-not [string]::IsNullOrWhiteSpace($step.description)) {
            $lines.Add("Obiettivo: $($step.description)")
        }
        $expectedValue = if ($step.PSObject.Properties.Name -contains 'expectedResult') { $step.expectedResult } else { $null }
        $expected = if ([string]::IsNullOrWhiteSpace($expectedValue)) {
            'Lo step termina senza errori e il risultato e verificabile.'
        }
        else { $expectedValue }
        $lines.Add("Risultato atteso: $expected")
        $tips = if ($step.PSObject.Properties.Name -contains 'tips') { @($step.tips) } else { @() }
        foreach ($tip in $tips) {
            if (-not [string]::IsNullOrWhiteSpace($tip)) { $lines.Add("Nota: $tip") }
        }
        if (($step.PSObject.Properties.Name -contains 'optional') -and $step.optional) {
            $lines.Add('Regola: questo step e opzionale e non viene incluso automaticamente in --all.')
        }
        if (($step.PSObject.Properties.Name -contains 'destructive') -and $step.destructive) {
            $lines.Add('Attenzione: questo step modifica o rimuove stato esistente; verificare target e parametri prima di confermare.')
        }

        Write-ShipyardGuide -Title "$($manifest.name) | $($step.id) - $($step.name)" -Lines $lines.ToArray()
    }
    catch {
        Write-Warning "Impossibile caricare le annotazioni didattiche per '$CallerScriptPath': $($_.Exception.Message)"
    }
}

# Quando Shipyard.Common.ps1 viene importato da uno step, PowerShell espone in
# MyInvocation.PSCommandPath il percorso dello script chiamante. In questo modo
# tutti gli step mostrano la guida del proprio procedure.json anche se vengono
# avviati direttamente, fuori dalla console .NET.
Show-ShipyardCurrentStepGuide -CallerScriptPath $MyInvocation.PSCommandPath

# --- Azure CLI dentro WSL: login e provider. Condivisi dalle procedure Azure Kubernetes e Azure AIO (preambolo).
function Connect-ShipyardWslAzure {
    # Autentica Azure CLI dentro WSL e seleziona la subscription della procedura.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $tenant = Get-ShipyardValue SHIPYARD_TENANT_ID
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    Invoke-WslAz -Distro $distro login --use-device-code --tenant $tenant --allow-no-subscriptions -o none
    Invoke-WslAz -Distro $distro account set --subscription $subscription
    Invoke-WslAz -Distro $distro account show --query '{subscription:name, subscriptionId:id, tenantId:tenantId, user:user.name}' -o table
}

function Register-ShipyardWslProviders {
    # Registra in modo idempotente i provider richiesti da Arc, AIO e ADR.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $providers = @('Microsoft.ExtendedLocation','Microsoft.Kubernetes','Microsoft.KubernetesConfiguration','Microsoft.IoTOperations','Microsoft.DeviceRegistry','Microsoft.SecretSyncController')
    foreach ($provider in $providers) {
        $q = ConvertTo-BashSingleQuoted $provider
        # Stringa tra apici singoli: in PowerShell \" non e' un escape e spezzava il comando in argomenti posizionali.
        $command = 'state=$(az provider show --namespace ' + $q + ' --query registrationState -o tsv); if [ "$state" != Registered ]; then az provider register --namespace ' + $q + ' --wait; fi'
        Invoke-WslBash -Distro $distro -Command $command
    }
}
