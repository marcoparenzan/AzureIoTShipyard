# Architettura desktop

- `src/AzureIoTShipyard.Desktop`: Windows Forms + BlazorWebView, UI Razor a piena finestra, Tailwind v4 CDN; nessun server HTTP o JavaScript applicativo necessario.
- `src/AzureIoTShipyard.Desktop.Core`: servizio DI, progetti, runner e selettori. Riusa catalogo, modelli e ConfigurationStore della console senza duplicare manifest.
- `src/AzureIoTShipyard.Desktop.Tests`: xUnit, fixture dei protocolli cloud e test di processi reali.
- `src/AzureIoTShipyard.Desktop.UiTests`: bUnit, salvataggio e browse/selezione.
- `procedures`: script originali copiati accanto all'eseguibile mantenendo percorsi relativi. Il browse ARM accetta anche l'assenza di ResourceType per esplorare tutte le risorse.

Ogni progetto ha settings.json, logs, certificates, scripts e resources suddivise per tipologia. ResourceInventoryStore salva i riferimenti selezionati in JSON individuali sotto resources/<tipo>, con chiave SHA-256 stabile e timestamp UTC, scrittura atomica e rifiuto di traversal/symlink. Non è un inventario sincronizzato o un backup di risorse cloud. Gli artefatti delle procedure seguono il contratto esistente del root di configurazione.

Esecuzione con ArgumentList, variabili ambiente e snapshot del progetto; stop al primo errore. La cancellazione termina l'albero processi locale, non annulla operazioni già accettate da Azure. I segreti noti vengono redatti nei log del backend; transcript autonomi degli script e output trasformati richiedono attenzione. L'export non incorpora segreti e conserva i percorsi degli script installati, quindi non è un pacchetto autonomo trasferibile senza procedure.

I test Azure sono simulati: non creano risorse o verificano permessi reali. La console può usare lo stesso progetto con `--config-path D:\Configurations\AzureIoTShipyard\projects\<nome>`.
