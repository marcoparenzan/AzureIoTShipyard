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

Un **/21 per ambiente**: altro ambiente, altra VNet (logicamente collegate dal progetto). L'indirizzo si sceglie con tre parametri:

- **famiglia**: `10` (10.x, secondo ottetto libero 0-255, default 15), `172` (172.16-31.x, default 16) oppure `192.168`;
- **secondo ottetto**: per 10.x e 172.x;
- **blocco** nel terzo ottetto: `0`, `8`, `16` o `24`. `auto` = dev 0, test 8, prod 16, stage 24; per l'ambiente «nessuno» e per custom il blocco va scelto.

La VNet è `<famiglia>.<secondo>.<blocco>.0/21` (quarto ottetto 0, maschera fissa). Lo stesso schema in ogni blocco, con `10.15.0.0/21` come esempio:

| Subnet | Indirizzo | Note |
|---|---|---|
| `aks` | `10.15.0.0/22` | creata |
| `services` | `10.15.4.0/24` | creata |
| spare | `10.15.5.0/24`, `10.15.6.0/25`, `10.15.6.128/25`, `10.15.7.0/26`, `10.15.7.64/26`, `10.15.7.128/27` | **lasciati liberi**, per le VM |
| `dns` | `10.15.7.160/27` | creata |
| `AzureBastionSubnet` | `10.15.7.192/27` | creata |
| `GatewaySubnet` | `10.15.7.224/27` | creata |

Gli spare restano aperti: una subnet ci nasce solo quando una VM la sceglie (vedi *Azure VM*), e solo con questi indirizzi. I blocchi dei vari ambienti non si sovrappongono (verificato da un test per ogni famiglia e blocco). Quattro CIDR espliciti (`vnetPrefix`, `servicesPrefix`, `gatewayPrefix`, `bastionPrefix`) sostituiscono il piano.

**Azure Bastion richiede una AzureBastionSubnet /26 o maggiore**, mentre il foglio usa un /27: con il piano standard la creazione della VNet funziona, ma l'operazione Bastion si ferma con un messaggio che lo spiega. Per usare il Bastion indicare `bastionPrefix` con un /26 libero, per esempio `10.15.7.0/26` (uno spare).

## Sicurezza

- La VM non riceve un IP pubblico.
- Password VM e pre-shared key VPN sono parametri `secret`: non sono scritti in `settings.json` e non vengono stampati.
- Il materiale legacy recuperato è archiviato fuori dal repository sotto la configuration root.
- La connessione VPN diventa `Connected` soltanto dopo aver configurato coerentemente il gateway remoto.

## Esecuzione consigliata

Eseguire gli step in ordine. VPN, VM e Bastion possono essere scelti separatamente dopo la VNet. La creazione del VPN Gateway può richiedere diverse decine di minuti.

## Codice VNet e resource group

Ogni VNet ha il suo resource group: il parametro *Codice VNet* (`SHIPYARD_VNET_CODE`) entra nel nome del resource group e delle risorse di rete (`<progetto><codice><ambiente><region>`) e nel tag `code`. Questa procedura non crea più il resource group delle VM: lo crea la procedura Azure VM. Vedi `docs/NAMING.md`.

## Il piano propone, la subnet nasce quando serve

Creare la VNet crea solo la subnet `dns`, che c'è sempre. Il piano (step 02) mostra gli indirizzi proposti per `aks`, `services`, `dns`, `GatewaySubnet`, `AzureBastionSubnet` e gli spazi `spare-*`, ma ogni altra subnet viene allocata solo al momento della decisione: la `GatewaySubnet` con lo step del VPN Gateway, la `AzureBastionSubnet` con Bastion, `aks`, `services` e gli spare quando una VM li sceglie (procedura Azure VM), con il nome proposto e modificabile. Il nome di una subnet non si può cambiare dopo la creazione. L'operazione distruttiva *Rimuovi subnet vuote del piano* elimina le subnet del piano create in anticipo (tranne `dns`) che non hanno risorse collegate; quelle in uso non vengono toccate.

## Bastion Developer

L'operazione *Azure Bastion* lavora su una VNet già creata: non mostra il piano né gli indirizzi, solo il codice e il nome della VNet, lo SKU e il nome dell'host. Lo SKU *Developer* di Azure Bastion non usa né IP pubblico né `AzureBastionSubnet`: lo step crea solo l'host sulla VNet. Si apre dal portale (Connect, Bastion), una sessione alla volta, e solo nelle region che lo offrono. Basic e Standard continuano a creare la subnet /26 e l'IP pubblico.
