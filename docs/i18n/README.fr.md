# WindowShuttle

<em>Déplacez les fenêtres d'un écran à l'autre sans les glisser — une par une ou tout l'écran d'un coup</em>

[⬇ Télécharger pour Windows](https://github.com/rockbenben/WindowShuttle/releases/latest)

Choisissez parmi les fichiers disponibles du release ; les anciennes versions peuvent ne proposer que des ZIP x64.

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #033](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23033-1f6feb)](https://github.com/rockbenben/365opensource)

<details>
<summary>Langues</summary>

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **Français** · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</details>

![Carte des moniteurs connectés selon leur disposition physique réelle](../images/main-en.png)

**Déplacer une fenêtre vers un autre moniteur ne devrait pas nécessiter un pénible glisser-déposer à travers tout le bureau.** Maintenez `Ctrl` et le clic droit, donnez un léger coup de souris vers l'écran souhaité, et la fenêtre sous votre curseur y est déjà. Besoin d'échanger tout l'écran ? Un simple raccourci permute toutes les fenêtres entre votre écran actuel et l'écran principal. WindowShuttle réside dans la barre d'état système et fonctionne immédiatement sans installation.

- **Balayez sans viser.** `Ctrl` + clic droit, lancez la souris vers un écran et relâchez. Vous pointiez déjà vers lui, aucun numéro d'écran à calculer. Mauvais geste ? `Ctrl` + clic du milieu annule immédiatement.
- **Une fenêtre ou tout l'écran, le même outil.** Sept actions adaptées : envoyer la fenêtre active, intervertir deux écrans complets ou rassembler toutes les fenêtres après avoir débranché un écran. Accessibles par raccourci clavier, souris, menu ou ligne de commande.
- **Géométrie recalculée, pas bêtement copiée.** La gestion d'écrans à DPI et résolutions mixtes est la norme : les fenêtres sont redimensionnées pour la cible, le mode maximisé reste maximisé et l'ancrage (Snap) conserve sa moitié ou son quart d'écran.
- **La carte des écrans est votre panneau de contrôle.** Le panneau supérieur affiche vos moniteurs dans leurs dimensions réelles. Glissez une fenêtre d'une carte à l'autre pour la transférer.
- **Portable ou installé, totalement hors ligne.** Un exécutable portable dans un ZIP ou l’installateur x64, sans compte utilisateur. Reste complètement hors ligne sauf si vous vérifiez manuellement les mises à jour. Conçu exclusivement pour Windows.

## Téléchargement

**[⬇ Obtenir la dernière version](https://github.com/rockbenben/WindowShuttle/releases/latest)**

- **`WindowShuttle-<version>-win-{x64,arm64}.zip`** —— Version autonome tout-en-un avec runtime .NET inclus. Décompressez et lancez.
- **`WindowShuttle-<version>-win-{x64,arm64}-needs-dotnet10.zip`** —— Version légère sans runtime, requiert [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- **`WindowShuttle-<version>-setup.exe`** — Installe l’application pour l’utilisateur actuel et inclut .NET (x64).

Sans signature payante, Windows SmartScreen affichera un message au premier lancement : cliquez sur **Informations complémentaires → Exécuter quand même**.

## Compatibilité

| Domaine | Prise en charge |
|---|---|
| **Système** | Windows 10 ou 11 sur x64, Windows 11 sur ARM64 |
| **Architecture** | ZIP pour x64 et ARM64 natif, installateur x64 |
| **.NET** | Version autonome sans prérequis ; version légère requiert [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| **Moniteurs** | 2 moniteurs ou plus |
| **DPI / Résolutions mixtes** | Entièrement pris en charge avec recalcul de géométrie |
| **Fenêtres Administrateur** | Nécessite d'exécuter WindowShuttle avec élévation de privilèges |

## Les sept actions

| Action | Raccourci clavier | Geste de souris | Description |
|---|---|---|---|
| **Échanger les écrans** | `Ctrl+Alt+1` | `Alt`+clic milieu | Permute toutes les fenêtres de l'écran actif avec l'écran principal |
| **Échanger les fenêtres de devant** | *(non assigné)* | `Alt`+clic droit | Échange uniquement les fenêtres au premier plan de chaque écran |
| **Envoyer vers le principal** | *(non assigné)* | *(non assigné)* | Déplace la fenêtre active vers l'écran principal |
| **Envoyer vers l'écran suivant** | *(non assigné)* | *(non assigné)* | Déplace la fenêtre vers l'écran de droite (boucle à gauche) |
| **Envoyer par direction** | *(geste seul)* | `Ctrl`+balayage clic droit | Déplace la fenêtre sous le curseur dans la direction balayée |
| **Tout rassembler** | *(non assigné)* | *(non assigné)* | Rapatrie toutes les fenêtres secondaires sur l'écran principal |
| **Annuler** | `Ctrl+Alt+2` | `Ctrl`+clic milieu | Annule le déplacement précédent et restaure les fenêtres |

**Numéro d'écran** (`identify`) — Affiche brièvement le numéro d'identification au centre de chaque écran.

Enregistrer le même geste pour une autre action le réattribue à cette action. Au chargement d’une ancienne configuration, vos gestes enregistrés ont priorité sur les gestes par défaut.

## Paramètres

- **Garder en arrière-plan à la fermeture** (Activé) — Fermer la fenêtre la masque dans la zone de notification.
- **Lancer avec Windows** (Désactivé) — Démarre discrètement dans la zone de notification au démarrage.
- **En administrateur** (Désactivé) — Enregistre une tâche planifiée avec privilèges élevés pour déplacer sans encombre les fenêtres administrateur (UIPI).
- **Récupérer les fenêtres hors écran** (Désactivé) — Rapatrie automatiquement les fenêtres orphelines lors du débranchement d'un moniteur.
- **Ignorer les applications en plein écran** (Activé) — Évite de perturber les jeux ou vidéos en plein écran.

## Ligne de commande (CLI)

`WindowShuttle.exe list`, `serve --stdio`, `swap`, `swap-top`, `to-primary`, `gather`, `to-next`, `identify`, `undo`, `--tray`, `--help`.

## À propos du 365 Open Source Plan

Projet **#033** du [365 Open Source Plan](https://github.com/rockbenben/365opensource) — une personne + l'IA, plus de 300 projets open source en un an.

[Proposez votre idée →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
