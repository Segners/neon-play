<p align="center">
  <img src="assets/neonplay-logo.png" alt="Neon Play Logo" width="136" />
</p>

<h1 align="center">Neon Play</h1>

<p align="center">
  <strong>Next-Gen Steam Remote Play Together Suite for Windows (64-bit)</strong><br/>
  <em>Jouez en coop en ligne à n'importe quel jeu local, émulateur ou programme hors-Steam — même avec des amis sans compte Steam.</em>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-00E5FF?style=flat-square" alt="Windows x64" />
  <img src="https://img.shields.io/badge/.NET-8.0%20WPF-8B5CF6?style=flat-square" alt=".NET 8 WPF" />
  <img src="https://img.shields.io/badge/Steam%20Engine-Dual--Layer%20Self--Healing-10B981?style=flat-square" alt="Self-Healing Engine" />
  <img src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" alt="MIT License" />
</p>

---

## Fonctionnalités

- **Moteur Steam 64-bit Auto-Adaptatif (*Dual-Layer Self-Healing*)**
  - **Couche 1 (`SteamUI.dll` PE Scanner)** : Découvre dynamiquement les slots `IClientEngine` (`GetIClientRemoteClientManager`, `GetIClientShortcuts`, `GetIClientControllerSerialized`) sans aucun offset codé en dur.
  - **Couche 2 (`steamclient64.dll` x86-64 Disassembler)** : Désassemble à la volée les instructions `LEA reg, [RIP + disp32]` pour résoudre chaque méthode interne par son nom et résister aux mises à jour du client Steam.
- **Interface Moderne Sans Bordure**
  - Fenêtre sombre aux coins arrondis Windows 11, bannière dynamique de votre bibliothèque Steam, recherche instantanée d'amis, favoris épinglés et bascule directe **FR / EN**.
- **Bouclier Anti-Capture (`WDA_EXCLUDEFROMCAPTURE`)**
  - Masque totalement la fenêtre **Neon Play**, vos liens privés et vos QR Codes sur le flux vidéo de vos invités — même pendant un partage d'écran complet.
- **Overlay HUD Transparent en Jeu**
  - Notifications *click-through* en haut à droite de l'écran (sans voler le focus du jeu) accompagnées d'effets sonores synthétisés PCM à la volée.
- **Centre de Contrôle Invités & Matrice des Manettes**
  - Switches individuels **Clavier / Souris / Manette** mémorisés par ami, **4 profils rapides en 1 clic** (*Accès Total*, *Manette seule*, *Clavier+Souris*, *Spectateur*) et mode **Pause Hôte**.
  - Réorganisation en direct des emplacements **Joueur 1 à Joueur 4+** avec détection du modèle de manette (*DualSense PS5*, *Xbox Series*, *Switch Pro*, *Steam Deck*, *Tactile*) et fonction **Vibrer** pour identifier une manette.
- **Liens Invités & QR Code ISO 18004 Intégré**
  - Invitez n'importe qui (même sur mobile, tablette ou TV via l'application gratuite **Steam Link**, sans compte Steam requis) avec génération instantanée de QR Code et export PNG.
- **Lanceur Universel (`.EXE` Hors-Steam & Partage d'Écran)**
  - Lancez vos jeux Steam installés, **n'importe quel `.exe` ou émulateur externe** avec audio isolé via raccourci temporaire auto-nettoyé, ou activez **Partager l'Écran** pour les jeux Xbox Game Pass / Epic Games.

---

## Raccourcis Globaux en Jeu

| Raccourci | Action |
|---|---|
| `Ctrl + Alt + L` | Copier ou créer instantanément un Lien Invité |
| `Ctrl + Alt + K` | Activer / couper le **Clavier** pour tous les invités |
| `Ctrl + Alt + M` | Activer / couper la **Souris** pour tous les invités |
| `Ctrl + Alt + C` | Activer / couper les **Manettes** pour tous les invités |
| `Ctrl + Alt + D` | **Pause Hôte** : couper temporairement tous les contrôles invités |
| `Ctrl + Alt + G` | Rendre les contrôles tels qu'ils étaient avant la pause |

---

## Compilation

Prérequis : [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) sur Windows 10/11 (64-bit). Aucune dépendance externe ni paquet NuGet requis.

```powershell
# Compiler en mode Release x64
dotnet build NeonPlay.sln -c Release

# Publier un exécutable autonome léger
dotnet publish src/NeonPlay/NeonPlay.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

---

## Avertissement

**Neon Play** interagit localement avec votre client Steam via ses interfaces internes non documentées afin d'activer la fonction officielle *Steam Remote Play Together*. Il ne modifie aucun fichier de jeu ni mémoire de processus. Non affilié à Valve Corporation. *Steam* et *Remote Play Together* sont des marques déposées de Valve Corporation.

## Licence & Crédits

Distribué sous licence [MIT](LICENSE).  
Remerciements à la communauté open-source Steamworks pour la documentation des interfaces internes Remote Play.
