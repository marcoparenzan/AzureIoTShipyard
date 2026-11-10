<#
.SYNOPSIS
    Gestisce device identity IoT Hub e relative credenziali.
.DESCRIPTION
    Supporta Microsoft Entra, certificati ADR emessi via DPS, certificati
    self-signed/thumbprint e chiavi simmetriche, mantenendo le private key locali.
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

function Invoke-Step02 {
    # Il ramo selezionato determina onboarding e materiale prodotto; i preflight
    # precedono sempre la generazione di una nuova private key.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    $authMethod = Get-ShipyardValue SHIPYARD_DEVICE_AUTH_METHOD

    if ($authMethod -eq 'x509_ca') {
        # Modalita ADR: enrollment X.509 (certificato di bootstrap) per onboarding, CSR per ottenere
        # il certificato operativo che il device userà con IoT Hub.
        $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
        $enrollmentId = Get-ShipyardValue SHIPYARD_DPS_ENROLLMENT_ID

        Write-Host "Verifico DPS '$dpsName' ed enrollment group '$enrollmentId' prima di generare materiale crittografico..." -ForegroundColor Cyan
        $dps = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'show', '--name', $dpsName, '--resource-group', $resourceGroup,
            '--query', 'name', '--output', 'tsv'
        ) -Quiet
        if ($dps.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($dps.Text)) {
            # Una sola alternativa è sicura da scegliere automaticamente; con
            # più DPS l'ambiguità richiede intervento dell'utente.
            $availableDps = Invoke-AzNative -Arguments @(
                'iot', 'dps', 'list', '--resource-group', $resourceGroup,
                '--query', '[].name', '--output', 'tsv'
            ) -Quiet
            [string[]]$dpsNames = if ($availableDps.ExitCode -eq 0) {
                @($availableDps.Text -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            }
            else { @() }
            if ($dpsNames.Count -eq 1) {
                Write-Warning "Il DPS configurato '$dpsName' non esiste. Uso l'unico DPS disponibile nel resource group: '$($dpsNames[0])'."
                $dpsName = $dpsNames[0].Trim()
            }
            else {
                $names = if ($dpsNames.Count -eq 0) { 'nessuno' } else { $dpsNames -join ', ' }
                throw "DPS '$dpsName' non trovato nel resource group '$resourceGroup'. DPS disponibili: $names. Selezionare il DPS corretto dalla console."
            }
        }

        $enrollment = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'enrollment-group', 'show', '--dps-name', $dpsName,
            '--resource-group', $resourceGroup, '--enrollment-id', $enrollmentId,
            '--query', 'enrollmentGroupId', '--output', 'tsv'
        ) -Quiet
        if ($enrollment.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($enrollment.Text)) {
            $availableEnrollments = Invoke-AzNative -Arguments @(
                'iot', 'dps', 'enrollment-group', 'list', '--dps-name', $dpsName,
                '--resource-group', $resourceGroup, '--query', '[].enrollmentGroupId', '--output', 'tsv'
            ) -Quiet
            [string[]]$enrollmentIds = if ($availableEnrollments.ExitCode -eq 0) {
                @($availableEnrollments.Text -split "`r?`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            }
            else { @() }
            if ($enrollmentIds.Count -eq 1) {
                Write-Warning "L'enrollment group configurato '$enrollmentId' non esiste. Uso l'unico enrollment disponibile: '$($enrollmentIds[0])'."
                $enrollmentId = $enrollmentIds[0].Trim()
            }
            else {
                $ids = if ($enrollmentIds.Count -eq 0) { 'nessuno' } else { $enrollmentIds -join ', ' }
                throw "Enrollment group '$enrollmentId' non trovato nel DPS '$dpsName'. Enrollment disponibili: $ids. Selezionare quello corretto dalla console oppure creare la catena con la procedura Certificati (operazione 'Crea catena a tre livelli')."
            }
        }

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
            '--certificate-file-path', $bootstrap.CertificatePath, '--key-file-path', $bootstrap.KeyPath,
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

    if ($authMethod -eq 'x509_thumbprint') {
        # Il certificato del device non si genera qui: si seleziona un certificato creato con la procedura Certificati
        # (o un file del progetto) oppure si inserisce l'impronta a mano.
        $certificateSource = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_SOURCE
        $secondaryThumbprint = $null
        if ($certificateSource -eq 'existing_certificate') {
            $certificateFile = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_FILE -Optional
            if ([string]::IsNullOrWhiteSpace($certificateFile)) {
                throw "Nessun certificato selezionato. Creare il certificato con la procedura Certificati (operazione 'Genera certificato self-signed del device') e selezionarlo, oppure usare l'origine 'manual_thumbprint'."
            }
            $certificatePassword = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_PASSWORD -Optional
            $primaryThumbprint = Get-ShipyardCertificateThumbprint -Path $certificateFile -Password $certificatePassword
            Write-Host "Thumbprint calcolato dal certificato selezionato: $primaryThumbprint" -ForegroundColor Green
        }
        elseif ($certificateSource -eq 'manual_thumbprint') {
            $primaryThumbprint = Get-ShipyardValue SHIPYARD_DEVICE_PRIMARY_THUMBPRINT
            $secondaryThumbprint = Get-ShipyardValue SHIPYARD_DEVICE_SECONDARY_THUMBPRINT -Optional
        }
        else { throw "Origine certificato non supportata: '$certificateSource'. Valori ammessi: existing_certificate, manual_thumbprint." }

        if ($primaryThumbprint -notmatch '^[A-Fa-f0-9]+$') {
            throw 'Il thumbprint primario deve contenere soltanto caratteri esadecimali, senza spazi o separatori.'
        }
        if (-not [string]::IsNullOrWhiteSpace($secondaryThumbprint) -and $secondaryThumbprint -notmatch '^[A-Fa-f0-9]+$') {
            throw 'Il thumbprint secondario deve contenere soltanto caratteri esadecimali, senza spazi o separatori.'
        }
        $arguments = @(
            'iot', 'hub', 'device-identity', 'create', '--hub-name', $hubName, '--resource-group', $resourceGroup,
            '--device-id', $deviceId, '--auth-method', $authMethod, '--primary-thumbprint', $primaryThumbprint,
            '--auth-type', 'login'
        )
        if (-not [string]::IsNullOrWhiteSpace($secondaryThumbprint)) {
            $arguments += @('--secondary-thumbprint', $secondaryThumbprint)
        }
        Invoke-Az @arguments
        Write-Host "IoT Hub ha registrato il thumbprint $primaryThumbprint; il certificato e la chiave restano locali." -ForegroundColor Green
        return
    }
    Invoke-Az iot hub device-identity create --hub-name $hubName --resource-group $resourceGroup --device-id $deviceId --auth-method $authMethod --auth-type login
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
