# Azure Resource Group

Procedura per i resource group del progetto. Un progetto può usarne più d'uno (per esempio ADR, Hub, rete, edge): il resource group è un attributo di ogni risorsa, non un parametro unico del progetto.

Operazioni: crea, mostra, elenca, elimina. Il nome si compone come `<progetto>[<modulo>]<ambiente><region>`, minuscolo e senza separatori (per esempio `demohubadrdevuks`). Il progetto è quello aperto, ambiente e region vengono dal contesto del progetto; il modulo è opzionale ma serve quando più resource group dello stesso progetto avrebbero lo stesso nome. Il form mostra sempre modulo, anteprima e campo che la sostituisce; se il campo è vuoto in creazione vale l'anteprima.

L'eliminazione è consentita solo per resource group con tag `managedBy=AzureIoTShipyard`, cioè creati da questa applicazione.
