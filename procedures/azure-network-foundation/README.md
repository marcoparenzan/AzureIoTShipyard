# Azure Network

Procedura tutorial per creare una fondazione Azure composta da VNet, subnet, VPN site-to-site e Azure Bastion. La VM Windows privata è nella procedura `azure-vm`, con il proprio script; il contesto di rete (nomi, CIDR, validazione) è condiviso in `_shared/powershell/Shipyard.Network.ps1`.

## Naming

Ogni risorsa segue la regola:

```text
<project-name>-<ruolo>-<region>
```

Esempio con progetto `thethingshub` e regione `uksouth`: `thethingshub-vnet-uksouth`.

L'ambiente (`dev`, `test`, `stage`, `prod` o una chiave personalizzata) viene applicato come tag. Se deve comparire anche nel nome, va incluso intenzionalmente nel project name, per esempio `thethingshub-dev`.

## Piano IP

I profili recuperati sono:

| Ambiente | VNet | Services | GatewaySubnet | AzureBastionSubnet |
|---|---|---|---|---|
| dev | `10.15.0.0/21` | `10.15.4.0/24` | `10.15.6.224/27` | `10.15.7.192/26` |
| test | `10.15.8.0/21` | `10.15.12.0/24` | `10.15.14.224/27` | `10.15.15.192/26` |
| prod | `10.15.16.0/21` | `10.15.20.0/24` | `10.15.22.224/27` | `10.15.23.192/26` |

Il foglio storico usava `/27` per Azure Bastion. La procedura usa `/26`, requisito dei nuovi deployment, e sposta GatewaySubnet per evitare sovrapposizioni. `stage` e `custom` richiedono i quattro CIDR espliciti perché non erano definiti nel piano originale.

## Sicurezza

- La VM non riceve un IP pubblico.
- Password VM e pre-shared key VPN sono parametri `secret`: non sono scritti in `settings.json` e non vengono stampati.
- Il materiale legacy recuperato è archiviato fuori dal repository sotto la configuration root.
- La connessione VPN diventa `Connected` soltanto dopo aver configurato coerentemente il gateway remoto.

## Esecuzione consigliata

Eseguire gli step in ordine. VPN, VM e Bastion possono essere scelti separatamente dopo la VNet. La creazione del VPN Gateway può richiedere diverse decine di minuti.
