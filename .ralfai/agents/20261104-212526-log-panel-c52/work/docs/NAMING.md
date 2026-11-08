# Naming e ambienti

## Regola canonica

Azure IoT Shipyard costruisce i nuovi nomi come:

```text
<project-name>-<ruolo>-<region>
```

I componenti vengono convertiti in minuscolo, i caratteri non alfanumerici diventano trattini e i trattini ripetuti vengono ridotti. Esempi:

| Risorsa | Ruolo | Esempio |
|---|---|---|
| Resource group rete | `network-rg` | `thethingshub-network-rg-uksouth` |
| Virtual network | `vnet` | `thethingshub-vnet-uksouth` |
| VPN Gateway | `vpn-gateway` | `thethingshub-vpn-gateway-uksouth` |
| VM | `vm` | `thethingshub-vm-uksouth` |
| Azure Bastion | `bastion` | `thethingshub-bastion-uksouth` |

## Ambiente

L'ambiente è obbligatorio e può essere `dev`, `test`, `stage`, `prod` oppure `custom`. Con `custom` viene richiesta una chiave libera. Il valore è salvato come default globale e applicato al tag `environment`; non viene aggiunto implicitamente ai nomi.

Questa separazione evita due fonti di verità. Quando occorrono risorse omonime per più ambienti nella stessa subscription e regione, includere l'ambiente nel project name, per esempio `thethingshub-dev`.

## Eccezioni Azure

Alcuni servizi impongono regole più restrittive. `New-ShipyardResourceName -Compact` rimuove i trattini e applica un limite esplicito, utile per Storage Account e Azure Container Registry. I nomi globalmente univoci possono richiedere un project name più specifico.

Le procedure esistenti continuano ad accettare i nomi già salvati, per non rinominare o duplicare risorse. Le descrizioni dei parametri devono proporre la regola canonica; le nuove procedure calcolano i nomi automaticamente.
