# DRIVR

**Gestionnaire de pilotes et d'entretien système 100 % local et open-source pour Windows.**

Construit avec **.NET 10 (WinForms)** + **Microsoft Edge WebView2**, sans télémétrie, sans publicité et compilable en un seul exécutable autonome (`DRIVR.exe`).

---

## Fonctionnalités

- **Analyse matérielle intelligente** — Détection WMI / PnP de tes composants clés (GPU dédié & intégré, stockage NVMe/SSD, réseau, audio, processeur, carte mère, RAM).
- **Mises à jour pilotes officielles** — Détection Windows Update + vérification en direct des pilotes officiels **NVIDIA GeForce Game Ready** et **AMD Adrenalin**, avec **téléchargement direct intégré** et barre de progression en temps réel.
- **Mode Simple & Mode Pro** — Interface épurée et pédagogique par défaut, ou vue technique complète (HWID, fichiers `.inf`, journaux de commandes locales, rollback).
- **Nettoyage sécurisé** — Suppression des fichiers temporaires Windows/utilisateur, caches shaders GPU (DirectX / AMD / NVIDIA), cache Windows Update, corbeille et anciens pilotes réellement remplacés (`pnputil`), avec détection des fichiers verrouillés.
- **Santé & Crashs** — Santé SMART des disques NVMe/SSD, santé batterie (PC portables), historique des crashs pilotes / BSOD / TDR sur 30 jours et copie en 1 clic de la configuration PC.
- **Optimisation FPS** — 7 réglages Windows vérifiés et 100 % réversibles (Mode Jeu, plan Performances élevées, Xbox DVR, HAGS, priorité MMCSS, bridage réseau, accélération souris) avec Score Gaming et profil Gaming en 1 clic.
- **Sauvegarde & Restauration** — Export des pilotes installés, restauration locale et création de points de restauration Windows.
- **Thème Clair & Sombre** — Design system minimaliste avec splash screen animé et transitions fluides entre vues.

---

## Compilation (Windows x64)

### Prérequis
- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Runtime Microsoft Edge WebView2 (préinstallé sur Windows 11)

### Lancer en développement
```powershell
dotnet run --project DRIVR.csproj
```

### Compiler l'exécutable autonome (`release\DRIVR.exe`)
```powershell
dotnet publish DRIVR.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false `
  -o release
```

---

## Structure du projet

```text
drivr/
├── Assets/          # Icône application (.ico / .png)
├── Models/          # Modèles matériels, nettoyage, santé système et optimisation
├── Services/        # Scanners WMI/PnP, NVIDIA/AMD live, cleaner, SMART, optimisation FPS
├── UI/              # Interface WebView2 (index.html, styles.css, app.js)
├── MainForm.cs      # Fenêtre frameless WinForms & pont RPC WebView2
├── Program.cs       # Point d'entrée
└── DRIVR.csproj     # Configuration .NET 10
```

## Licence

MIT
