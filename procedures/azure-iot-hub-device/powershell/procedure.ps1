<#
.SYNOPSIS
    Gestisce device identity IoT Hub e relative credenziali.
.DESCRIPTION
    Solo certificati; il flusso dipende dalla modalita' dello hub (tag provisioning): ADR (CSR via DPS),
    DPS classico (leaf firmato dalla CA del progetto) o solo hub (self-signed/thumbprint).
    Le private key restano locali.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('00', '01', '02', '03', '04', '05', '06')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Ensure-DpsDataPlaneAccess {
    # Owner/Contributor ARM non implicano accesso alle service API DPS. Questa
    # funzione assegna il ruolo dati sul singolo DPS e ne verifica la propagazione.
    param(
        [Parameter(Mandatory)][string]$DpsName,
        [Parameter(Mandatory)][string]$ResourceGroup,
        [Parameter(Mandatory)][string]$EnrollmentId
    )

    $testArguments = @(
        'iot', 'dps', 'enrollment-group', 'show', '--dps-name', $DpsName,
        '--resource-group', $ResourceGroup, '--enrollment-id', $EnrollmentId,
        '--auth-type', 'login', '--output', 'none'
    )
    $access = Invoke-AzNative -Arguments $testArguments -Quiet
    if ($access.ExitCode -eq 0) {
        Write-Host 'Accesso Microsoft Entra al data-plane DPS gia disponibile.' -ForegroundColor Green
        return
    }
    if ($access.Text -notmatch '401002|Authorization failed|data-plane permission') {
        throw "Verifica dell'accesso data-plane DPS non riuscita: $($access.Text.Trim())"
    }

    $dps = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'show', '--name', $DpsName, '--resource-group', $ResourceGroup,
        '--query', 'id', '--output', 'tsv'
    ) -Quiet
    if ($dps.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($dps.Text)) { throw "DPS '$DpsName' non trovato." }

    $account = Invoke-AzNative -Arguments @('account', 'show', '--query', 'user', '--output', 'json') -Quiet
    if ($account.ExitCode -ne 0) { throw 'Impossibile leggere il principal della sessione Azure CLI.' }
    $user = $account.Text | ConvertFrom-Json
    if ($user.type -eq 'user') {
        $principal = Invoke-AzNative -Arguments @('ad', 'signed-in-user', 'show', '--query', 'id', '--output', 'tsv') -Quiet
        $principalType = 'User'
    }
    else {
        $principal = Invoke-AzNative -Arguments @('ad', 'sp', 'show', '--id', $user.name, '--query', 'id', '--output', 'tsv') -Quiet
        $principalType = 'ServicePrincipal'
    }
    if ($principal.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($principal.Text)) {
        throw 'Impossibile risolvere object ID e tipo del principal connesso.'
    }

    $roleName = 'Device Provisioning Service Data Contributor'
    $roleDefinitionId = 'dfce44e4-17b7-4bd1-a6d1-04996ec95633'
    $roles = Invoke-AzNative -Arguments @(
        'role', 'assignment', 'list', '--assignee-object-id', $principal.Text.Trim(),
        '--scope', $dps.Text.Trim(), '--include-inherited',
        '--query', '[].roleDefinitionId', '--output', 'tsv'
    ) -Quiet
    $hasRole = $roles.ExitCode -eq 0 -and $roles.Text -match [regex]::Escape($roleDefinitionId)
    if (-not $hasRole) {
        Write-Host "Assegno '$roleName' sul solo DPS '$DpsName'..." -ForegroundColor Cyan
        Invoke-Az role assignment create `
            --assignee-object-id $principal.Text.Trim() `
            --assignee-principal-type $principalType `
            --role $roleDefinitionId `
            --scope $dps.Text.Trim() `
            -o none
    }
    else {
        Write-Host "Il ruolo '$roleName' e gia assegnato; verifico la propagazione data-plane." -ForegroundColor Yellow
    }

    for ($attempt = 1; $attempt -le 12; $attempt++) {
        Write-Host "Verifica propagazione RBAC DPS ($attempt/12)..." -ForegroundColor DarkGray
        if ($attempt -gt 1) { Start-Sleep -Seconds 10 }
        $access = Invoke-AzNative -Arguments $testArguments -Quiet
        if ($access.ExitCode -eq 0) {
            Write-Host 'Accesso Microsoft Entra al data-plane DPS verificato.' -ForegroundColor Green
            return
        }
    }
    throw "Il ruolo '$roleName' esiste ma il data-plane DPS non lo riconosce ancora. Attendere alcuni minuti e rieseguire lo step."
}

function Invoke-Step00 {
    # Prepara Azure CLI e garantisce IoT Hub Data Contributor allo scope minimo.
    $tenantId = Get-ShipyardValue SHIPYARD_TENANT_ID
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    Initialize-AzureContext -TenantId $tenantId -SubscriptionId $subscriptionId
    Ensure-AzCliExtension -Name azure-iot -RequiredVersion 1.0.0b2 -AllowPreview

    Write-Host "Verifica accesso Microsoft Entra al device registry di '$hubName'..." -ForegroundColor Cyan
    $access = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'device-identity', 'list', '--hub-name', $hubName, '--resource-group', $resourceGroup,
        '--auth-type', 'login', '--output', 'none'
    ) -Quiet
    if ($access.ExitCode -eq 0) {
        Write-Host 'Accesso Microsoft Entra al device registry gia disponibile.' -ForegroundColor Green
        return
    }
    if ($access.Text -notmatch 'IotHubUnauthorized|not authorized|assigned permissions') {
        throw "Verifica dell'accesso data-plane non riuscita: $($access.Text.Trim())"
    }

    $hub = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'show', '--name', $hubName, '--resource-group', $resourceGroup,
        '--query', 'id', '--output', 'tsv'
    ) -Quiet
    if ($hub.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($hub.Text)) { throw "IoT Hub '$hubName' non trovato." }

    $account = Invoke-AzNative -Arguments @('account', 'show', '--query', 'user', '--output', 'json') -Quiet
    if ($account.ExitCode -ne 0) { throw 'Impossibile leggere il principal della sessione Azure CLI.' }
    $user = $account.Text | ConvertFrom-Json
    if ($user.type -eq 'user') {
        $principal = Invoke-AzNative -Arguments @('ad', 'signed-in-user', 'show', '--query', 'id', '--output', 'tsv') -Quiet
        $principalType = 'User'
    }
    else {
        $principal = Invoke-AzNative -Arguments @('ad', 'sp', 'show', '--id', $user.name, '--query', 'id', '--output', 'tsv') -Quiet
        $principalType = 'ServicePrincipal'
    }
    if ($principal.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($principal.Text)) {
        throw 'Impossibile risolvere object ID e tipo del principal connesso.'
    }

    $roles = Invoke-AzNative -Arguments @(
        'role', 'assignment', 'list', '--assignee-object-id', $principal.Text.Trim(), '--scope', $hub.Text.Trim(),
        '--include-inherited', '--query', '[].roleDefinitionName', '--output', 'tsv'
    ) -Quiet
    $roleNames = if ($roles.ExitCode -eq 0) { @($roles.Text.Trim() -split "`r?`n") } else { @() }
    $effectiveRole = $roleNames | Where-Object { $_ -eq 'IoT Hub Data Contributor' } | Select-Object -First 1
    if ($effectiveRole) {
        Write-Host "Il ruolo '$effectiveRole' e gia assegnato; verifico la propagazione data-plane." -ForegroundColor Yellow
    }
    else {
        Write-Host "Assegnazione IoT Hub Data Contributor sul solo Hub '$hubName'..." -ForegroundColor Cyan
        Invoke-Az role assignment create --assignee-object-id $principal.Text.Trim() --assignee-principal-type $principalType --role 'IoT Hub Data Contributor' --scope $hub.Text.Trim() -o none
    }

    for ($attempt = 1; $attempt -le 6; $attempt++) {
        Write-Host "Verifica propagazione RBAC ($attempt/6)..." -ForegroundColor DarkGray
        if ($attempt -gt 1) { Start-Sleep -Seconds 10 }
        $access = Invoke-AzNative -Arguments @(
            'iot', 'hub', 'device-identity', 'list', '--hub-name', $hubName, '--resource-group', $resourceGroup,
            '--auth-type', 'login', '--output', 'none'
        ) -Quiet
        if ($access.ExitCode -eq 0) {
            Write-Host 'Accesso Microsoft Entra al device registry verificato.' -ForegroundColor Green
            return
        }
    }
    throw 'Il ruolo esiste ma il data-plane non lo riconosce ancora. Attendere alcuni minuti e rieseguire lo step 00.'
}

function Invoke-Step01 {
    # Elenco data-plane autenticato con Entra, compatibile con DisableLocalAuth.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    Invoke-Az iot hub device-identity list --hub-name $hubName --resource-group $resourceGroup --auth-type login -o table
}

function Resolve-ShipyardDpsEnrollment {
    # DPS ed enrollment group da usare: il valore indicato se esiste, altrimenti l'unico disponibile;
    # con piu' scelte (o nessuna) serve l'utente. Vale per i flussi DPS (classico e ADR).
    param([Parameter(Mandatory)][string]$ResourceGroup)

    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME -Optional
    $enrollmentId = Get-ShipyardValue SHIPYARD_DPS_ENROLLMENT_ID -Optional
    Write-Host "Verifico DPS '$dpsName' ed enrollment group '$enrollmentId' prima di generare materiale crittografico..." -ForegroundColor Cyan

    $dpsOk = $false
    if (-not [string]::IsNullOrWhiteSpace($dpsName)) {
        $dps = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'show', '--name', $dpsName, '--resource-group', $ResourceGroup,
            '--query', 'name', '--output', 'tsv'
        ) -Quiet
        $dpsOk = $dps.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($dps.Text)
    }
    if (-not $dpsOk) {
        $availableDps = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'list', '--resource-group', $ResourceGroup, '--query', '[].name', '--output', 'tsv'
        ) -Quiet
        # @(if ...) restituisce sempre un array (anche vuoto): con uno [string[]] assegnato da un'espressione senza
        # risultati si otteneva $null e '.Count' falliva in strict mode.
        $dpsNames = @(if ($availableDps.ExitCode -eq 0) {
            $availableDps.Text -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        })
        if ($dpsNames.Count -eq 1) {
            Write-Warning "Uso l'unico DPS disponibile nel resource group: '$($dpsNames[0])'."
            $dpsName = $dpsNames[0].Trim()
        }
        else {
            $names = if ($dpsNames.Count -eq 0) { 'nessuno' } else { $dpsNames -join ', ' }
            throw "DPS '$dpsName' non indicato o non trovato nel resource group '$ResourceGroup'. DPS disponibili: $names. Selezionare il DPS corretto dalla console."
        }
    }

    $enrollmentOk = $false
    if (-not [string]::IsNullOrWhiteSpace($enrollmentId)) {
        $enrollment = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'enrollment-group', 'show', '--dps-name', $dpsName,
            '--resource-group', $ResourceGroup, '--enrollment-id', $enrollmentId,
            '--query', 'enrollmentGroupId', '--output', 'tsv'
        ) -Quiet
        $enrollmentOk = $enrollment.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($enrollment.Text)
    }
    if (-not $enrollmentOk) {
        $availableEnrollments = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'enrollment-group', 'list', '--dps-name', $dpsName,
            '--resource-group', $ResourceGroup, '--query', '[].enrollmentGroupId', '--output', 'tsv'
        ) -Quiet
        $enrollmentIds = @(if ($availableEnrollments.ExitCode -eq 0) {
            $availableEnrollments.Text -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        })
        if ($enrollmentIds.Count -eq 1) {
            Write-Warning "Uso l'unico enrollment group disponibile: '$($enrollmentIds[0])'."
            $enrollmentId = $enrollmentIds[0].Trim()
        }
        else {
            $ids = if ($enrollmentIds.Count -eq 0) { 'nessuno' } else { $enrollmentIds -join ', ' }
            throw "Enrollment group '$enrollmentId' non indicato o non trovato nel DPS '$dpsName'. Enrollment disponibili: $ids. Selezionare quello corretto dalla console oppure crearlo con la procedura Azure IoT Hub (modalita' DPS o ADR)."
        }
    }
    return [pscustomobject]@{ DpsName = $dpsName; EnrollmentId = $enrollmentId }
}

function Invoke-Step02 {
    # Sono tutti flussi con certificato; la modalita' dello hub (tag 'provisioning', altrimenti dedotta
    # dai collegamenti) sceglie quale. I preflight precedono sempre la generazione di una nuova private key.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    $hubMode = Get-ShipyardIotHubMode -HubName $hubName -ResourceGroup $resourceGroup
    $source = if ($hubMode.Source -eq 'tag') { 'dal tag provisioning' } else { 'dedotta dai collegamenti (nessun tag provisioning sullo hub)' }
    Write-Host "Modalita' dello hub '$hubName': $($hubMode.Mode), $source." -ForegroundColor Cyan
    $authMethod = switch ($hubMode.Mode) { 'adr' { 'x509_ca' } 'dps' { 'x509_classic_ca' } default { 'x509_thumbprint' } }

    if ($authMethod -eq 'x509_ca') {
        # Modalita ADR: enrollment X.509 (certificato di bootstrap) per onboarding, CSR per ottenere
        # il certificato operativo che il device userà con IoT Hub.
        $target = Resolve-ShipyardDpsEnrollment -ResourceGroup $resourceGroup
        $dpsName = $target.DpsName
        $enrollmentId = $target.EnrollmentId

        Ensure-DpsDataPlaneAccess -DpsName $dpsName -ResourceGroup $resourceGroup -EnrollmentId $enrollmentId

        $outputDirectory = Get-ShipyardCertificateDirectory -DeviceId $deviceId
        Write-Host "Genero chiave privata ECC P-384 e CSR SHA-384 con subject CN=$deviceId..." -ForegroundColor Cyan
        $material = New-ShipyardCertificateSigningRequest -DeviceId $deviceId -OutputDirectory $outputDirectory

        Write-Host "Genero il certificato di bootstrap (firmato dalla CA di bootstrap) con CN=$deviceId..." -ForegroundColor Cyan
        $bootstrap = New-ShipyardBootstrapDeviceCertificate -DeviceId $deviceId -OutputDirectory $outputDirectory

        Write-Host "Richiedo a DPS il certificato operativo emesso dalla CA ADR..." -ForegroundColor Cyan
        $registration = Invoke-AzNative -Arguments @(
            'iot', 'device', 'registration', 'create',
            '--dps-name', $dpsName, '--resource-group', $resourceGroup,
            '--registration-id', $deviceId,
            '--certificate-file-path', $bootstrap.ChainPath, '--key-file-path', $bootstrap.KeyPath,
            '--auth-type', 'login', '--csr', $material.CsrPath,
            '--timeout', '120', '--output', 'json'
        ) -Quiet
        if ($registration.ExitCode -ne 0) {
            $errorPath = Join-Path $outputDirectory 'dps-registration-error.log'
            [IO.File]::WriteAllText($errorPath, $registration.Text, [Text.UTF8Encoding]::new($false))
            Write-Host $registration.Text -ForegroundColor Red
            throw "Provisioning DPS non riuscito. La chiave e la CSR restano disponibili in '$outputDirectory'; errore completo in '$errorPath'."
        }

        $responsePath = Join-Path $outputDirectory 'dps-registration.json'
        [IO.File]::WriteAllText($responsePath, $registration.Text, [Text.UTF8Encoding]::new($false))
        $response = $registration.Text | ConvertFrom-Json
        $state = if ($null -ne $response.registrationState) { $response.registrationState } else { $response }
        if ($state.status -and $state.status -ne 'assigned') {
            throw "DPS ha restituito lo stato '$($state.status)'. Consultare '$responsePath'."
        }
        $chain = @($state.issuedCertificateChain)
        # La preview non garantisce ordine/encoding della catena: ogni elemento
        # viene esportato soltanto se .NET lo riconosce come certificato DER.
        $pemParts = [System.Collections.Generic.List[string]]::new()
        for ($index = 0; $index -lt $chain.Count; $index++) {
            try {
                $bytes = [Convert]::FromBase64String([string]$chain[$index])
                $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes)
                try {
                    $chainPath = Join-Path $outputDirectory ('issued-chain-{0:d2}.pem' -f ($index + 1))
                    # RawData e' sempre il DER: DPS puo' restituire l'elemento come PEM (testo) in Base64, e riscrivere $bytes lo codificherebbe due volte.
                    Write-ShipyardPemFile -Path $chainPath -Label 'CERTIFICATE' -Bytes $certificate.RawData
                    $pemParts.Add([IO.File]::ReadAllText($chainPath))
                    Write-Host "Certificato catena $($index + 1): $($certificate.Subject)" -ForegroundColor DarkGray
                }
                finally { $certificate.Dispose() }
            }
            catch {
                Write-Warning "L'elemento $($index + 1) della catena DPS non e un certificato DER Base64 riconoscibile; resta preservato nel JSON originale."
            }
        }
        if ($pemParts.Count -gt 0) {
            [IO.File]::WriteAllText(
                (Join-Path $outputDirectory 'issued-chain.pem'),
                [string]::Join('', $pemParts),
                [Text.UTF8Encoding]::new($false)
            )
            # Il certificato emesso dalla catena ADR e' un certificato del progetto: va nell'inventario (la chiave privata no).
            Write-ShipyardResource -Kind configurationCertificate -Value (Join-Path $outputDirectory 'issued-chain.pem') `
                -Label "$deviceId (emesso da DPS)" -Details "catena emessa da DPS · $($pemParts.Count) certificati · $dpsName/$enrollmentId"
        }
        Write-Host "Provisioning completato. Artefatti del device: $outputDirectory" -ForegroundColor Green
        Write-Host 'Proteggere device-private-key.pem: e la credenziale privata del device e non va distribuita con il materiale didattico.' -ForegroundColor Yellow
        return
    }

    if ($authMethod -eq 'x509_classic_ca') {
        # DPS classico (senza ADR): un solo leaf firmato dalla CA self-signed del progetto, valido per DPS e per lo hub.
        # DPS crea la device identity alla prima registrazione.
        $target = Resolve-ShipyardDpsEnrollment -ResourceGroup $resourceGroup
        Ensure-DpsDataPlaneAccess -DpsName $target.DpsName -ResourceGroup $resourceGroup -EnrollmentId $target.EnrollmentId

        $validDaysText = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_VALID_DAYS -Default '90' -Optional
        $validDays = 0
        if (-not [int]::TryParse($validDaysText, [ref]$validDays) -or $validDays -lt 1) { throw 'La validita del certificato deve essere un numero intero di giorni positivo.' }
        $outputDirectory = Get-ShipyardCertificateDirectory -DeviceId $deviceId
        Write-Host "Genero chiave ECC P-384 e certificato leaf CN=$deviceId firmato dalla CA classica ($validDays giorni)..." -ForegroundColor Cyan
        $leaf = New-ShipyardClassicLeafCertificate -DeviceId $deviceId -OutputDirectory $outputDirectory -ValidDays $validDays
        $ca = Get-ShipyardClassicCa
        Copy-Item -LiteralPath $ca.CertificatePath -Destination (Join-Path $outputDirectory 'ca-certificate.pem')

        Write-Host 'Registro il device a DPS presentando il certificato...' -ForegroundColor Cyan
        $registration = Invoke-AzNative -Arguments @(
            'iot', 'device', 'registration', 'create',
            '--dps-name', $target.DpsName, '--resource-group', $resourceGroup,
            '--registration-id', $deviceId,
            '--certificate-file-path', $leaf.ChainPath, '--key-file-path', $leaf.KeyPath,
            '--auth-type', 'login', '--timeout', '120', '--output', 'json'
        ) -Quiet
        if ($registration.ExitCode -ne 0) {
            $errorPath = Join-Path $outputDirectory 'dps-registration-error.log'
            [IO.File]::WriteAllText($errorPath, $registration.Text, [Text.UTF8Encoding]::new($false))
            Write-Host $registration.Text -ForegroundColor Red
            throw "Registrazione DPS non riuscita. Chiave e certificato restano in '$outputDirectory'; errore completo in '$errorPath'."
        }
        [IO.File]::WriteAllText((Join-Path $outputDirectory 'dps-registration.json'), $registration.Text, [Text.UTF8Encoding]::new($false))
        Write-ShipyardResource -Kind configurationCertificate -Value $leaf.CertificatePath `
            -Label "$deviceId (CA classica)" -Details "leaf firmato dalla CA classica · scade $($leaf.NotAfter.ToString('yyyy-MM-dd')) · $($target.DpsName)/$($target.EnrollmentId)"
        Write-Host "Registrazione completata. Certificato: $($leaf.CertificatePath) (thumbprint $($leaf.Thumbprint))" -ForegroundColor Green
        Write-Host 'Proteggere device-private-key.pem: e la credenziale privata del device e non va distribuita.' -ForegroundColor Yellow
        return
    }

    # Solo Hub (nessun DPS): certificato self-signed generato qui; IoT Hub memorizza soltanto l'impronta.
    $validDaysText = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_VALID_DAYS -Default '365' -Optional
    $validDays = 0
    if (-not [int]::TryParse($validDaysText, [ref]$validDays) -or $validDays -lt 1) { throw 'La validita del certificato deve essere un numero intero di giorni positivo.' }
    $outputDirectory = Get-ShipyardCertificateDirectory -DeviceId $deviceId
    Write-Host "Genero certificato self-signed ECC P-384 per '$deviceId' ($validDays giorni)..." -ForegroundColor Cyan
    $material = New-ShipyardSelfSignedCertificate -DeviceId $deviceId -OutputDirectory $outputDirectory -ValidDays $validDays
    Invoke-Az iot hub device-identity create --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --auth-method x509_thumbprint --primary-thumbprint $material.Thumbprint --auth-type login
    Write-ShipyardResource -Kind configurationCertificate -Value $material.CertificatePath `
        -Label "$deviceId (self-signed)" -Details "thumbprint $($material.Thumbprint) · valido $validDays giorni"
    Write-Host "IoT Hub ha registrato il thumbprint $($material.Thumbprint); certificato e chiave restano in '$outputDirectory'." -ForegroundColor Green
    Write-Host 'Proteggere device-private-key.pem: e la credenziale privata del device e non va distribuita.' -ForegroundColor Yellow
}

function Invoke-Step03 {
    # Mostra metadati e configurazione auth senza richiedere chiavi SAS locali.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    Invoke-Az iot hub device-identity show --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --auth-type login
}

function Invoke-Step04 {
    # Riabilita una identity esistente senza modificarne le credenziali.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    Invoke-Az iot hub device-identity update --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --status enabled --auth-type login
}

function Invoke-Step05 {
    # Disabilita l'accesso mantenendo la identity per una successiva riattivazione.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    Invoke-Az iot hub device-identity update --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --status disabled --auth-type login
}

function Invoke-Step06 {
    # Eliminazione irreversibile; la conferma è gestita dalla console tramite manifest.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    Invoke-Az iot hub device-identity delete --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --auth-type login
}

switch ($StepId) {
    # Dispatcher della procedura consolidata.
    '00' { Invoke-Step00 }
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '06' { Invoke-Step06 }
}
