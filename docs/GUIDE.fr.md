# Guide d'utilisation : sauvegarder et restaurer Windows avec FogBackup

*English version: [GUIDE.md](GUIDE.md).*

Pour FogBackup 0.12.5, fogx et FOG 1.6.1. Présentation du projet :
[README.md](../README.md) ; organisation de l'ensemble (en anglais) :
[ARCHITECTURE.md](ARCHITECTURE.md) ; installation du serveur : [INSTALL.md](INSTALL.md) ;
détails techniques de l'extension : [fos-extension/README.md](../fos-extension/README.md).

Dans ce guide, `192.0.2.10` désigne l'adresse de votre serveur FOG
(`192.0.2.20` pour un second) : la remplacer par la vôtre. Les captures
d'écran viennent du mode démo de FogBackup (`FogBackup.exe --demo`) : un PC
fictif « OFFICE-PC », deux serveurs FOG fictifs, « Office » et « Travel », et
des sauvegardes fictives, pour montrer les écrans sans vrai réseau.
L'interface de FogBackup est en anglais ; ses libellés sont cités tels quels.

## Le principe

**FogBackup** est une application Windows, installée sur chaque PC depuis le
serveur FOG et tenue à jour par lui. Elle prépare le serveur FOG, fait
redémarrer le PC sur le réseau et suit l'opération jusqu'au bout. C'est
**FOS**, le petit Linux de FOG chargé par le réseau, qui lit ou écrit le
disque pendant que Windows est arrêté, avec l'extension **fogx**.

Ce qui est sauvegardé : **Windows (C:) et ses partitions de démarrage**
(EFI, MSR, Recovery). Ce qui ne l'est pas, sauf demande : les **partitions de
données** (D: et autres), ni lues à la sauvegarde, ni écrasées à une
restauration sur le même disque. Les fichiers de l'utilisateur se sauvegardent
à part (logiciel de sauvegarde de fichiers, copie manuelle…). Exception,
rare : une partition de données du disque de Windows peut être ajoutée à
**une** sauvegarde (voir « Sauvegarder ce PC »).

Une sauvegarde est une **image datée** sur le stockage du serveur FOG : on
garde l'historique et on choisit la date à restaurer. Avec plusieurs
serveurs FOG, une sauvegarde peut être copiée de l'un à l'autre.

![Architecture d'ensemble de FogBackup et fogx](architecture.svg)

L'ensemble, pièce par pièce : [ARCHITECTURE.md](ARCHITECTURE.md).

| Nom de la sauvegarde | Contenu | Se restaure sur |
| --- | --- | --- |
| `<pc>-os-<date>` | Windows et partitions de démarrage (par défaut) | le même disque, un disque neuf, plus grand ou plus petit |
| `<pc>-osdata-<date>` | idem, plus une ou plusieurs partitions de données cochées (rare) | idem ; les données ne sont remises que sur demande |
| `<pc>-win-<date>` | C: seule (« Include system partitions » décoché) | le même disque seulement |
| `…-small` | copie réduite d'une sauvegarde `-os-`, faite sur le serveur | un disque plus petit |

![Ce qui est sauvegardé, et ce qu'une restauration écrit](img/partitions.svg)

Durées constatées sur un PC de bureau d'essai : sauvegarde 3 à 5 min,
restauration 3 à 4 min (C: de 13 Go compressés), copie réduite 20 à 25 min
sur le serveur. Avec une partition de données de 11 Go occupés (`-osdata-`) :
sauvegarde 5 min, restauration 2 min 30 sans les données, 4 min avec.

## Avant tout : préparer un PC (une seule fois)

### Matériel

- **Câble Ethernet** branché : le démarrage réseau ne passe pas par le Wi-Fi
  (portable sans prise : adaptateur USB, voir ci-dessous).

### Adaptateur réseau USB : la clé FogBackup NetBoot (0.12.5)

Un PC sans prise réseau (Surface, ultraportable) se branche par un
adaptateur USB. Beaucoup de firmwares ne savent pas démarrer sur le réseau
par un adaptateur qui n'est pas de leur marque (une Surface Pro 7 ignore un
ASIX AX88179). La clé **FogBackup NetBoot** le fait à leur place : elle
démarre le chargeur réseau de FOG, qui pilote lui-même l'adaptateur, puis
tout se passe comme d'habitude.

- `FogBackup_NetBoot.iso` se prend sur un serveur
  (`http://<serveur>/fogbackup/FogBackup_NetBoot.iso`) et se dépose sur une
  clé Ventoy, à côté de FogBackup Rescue.
- **Secure Boot coupé** sur ce PC (le chargeur n'est pas signé). Si
  BitLocker est actif, couper Secure Boot fait demander la clé de
  récupération au démarrage suivant : l'avoir sous la main, ou suspendre
  BitLocker avant.
- FogBackup le repère tout seul (adaptateur USB sans entrée de démarrage
  réseau à son nom dans le firmware) : l'accueil le signale en orange sur
  la ligne du câble, et les écrans de sauvegarde et de restauration le
  rappellent.
- Au moment de sauvegarder : **USB Storage en tête** de l'ordre de
  démarrage, clé branchée, puis **Restart and back up**. Au redémarrage,
  dans le menu Ventoy : FogBackup_NetBoot.iso. Retirer la clé dès que la
  copie a commencé ; remettre Windows Boot Manager en tête ensuite.
- Un seul port USB libre ? Clé sur l'USB-C (ou petit adaptateur USB-C vers
  USB-A), adaptateur réseau sur l'USB-A.
- FogBackup reconnaît un tel PC par sa carte **Wi-Fi** intégrée (adresse
  permanente), jamais par l'adaptateur USB, qui peut passer d'un PC à
  l'autre (0.12.4).
- Le PC doit être sur le **même réseau local** que le serveur FOG.

### BIOS / UEFI

- Mode **UEFI** (pas « Legacy », pas « CSM »).
- **Démarrage réseau UEFI IPv4 activé**. Sur un HP ProDesk : Advanced →
  Option ROM Launch Policy → **All UEFI**. Sur un Dell : Integrated NIC =
  Enabled w/PXE. Sur une carte mère MSI (Z890…) : Settings → Advanced →
  Network Stack Configuration → Network Stack et IPv4 PXE Support = Enabled.
  Sur une ASUS : Advanced → Network Stack Configuration, idem ; les entrées
  « UEFI: PXE IP4… » n'apparaissent qu'après **F10 (Save & Exit) puis retour
  dans le BIOS**. Sur un HP récent (ProBook G8…), le code à 4 chiffres demandé
  au redémarrage après un changement de Secure Boot se tape **sans Maj**
  (clavier QWERTY).
- **Windows Boot Manager en premier** dans l'ordre de démarrage : FogBackup
  programme lui-même le démarrage réseau, une seule fois, quand il en a besoin.
- **Secure Boot** : actif ou non, les deux marchent (actif : voir
  « Secure Boot » plus bas, une étape de plus la première fois).
- Ne **jamais** cocher « Reset Secure Boot keys to factory defaults » (MSI :
  « Restore Factory Keys », « Reset to Setup Mode », « Delete keys ») : Windows
  a installé les certificats Microsoft 2023, que les clés d'usine n'ont pas
  forcément, et le PC pourrait ne plus démarrer Windows avec Secure Boot
  actif. Désactiver Secure Boot ne touche pas aux clés. L'activation de
  Windows n'en dépend pas.

### PC à plusieurs disques

Avec FogBackup **0.5.3 ou plus récent**, rien de particulier à faire, à une
condition : **lancer la sauvegarde depuis FogBackup sur le PC lui-même**.
FogBackup inscrit alors dans FOG l'identifiant du disque de Windows
(`fogx_disk`). fogx travaille sur ce disque et sur aucun autre, même si les
SSD ont changé d'emplacement sur la carte mère entre la sauvegarde et la
restauration.

- Au début de la tâche, l'écran du PC montre le disque choisi :
  `fogx: /dev/nvme1n1 (fogx_disk, CT2000T700SSD3)`.
- Disque de Windows remplacé par un **neuf** : fogx prend le seul disque
  vierge.
- Disque de Windows remplacé par un disque **déjà utilisé** : fogx refuse
  (aucun disque ne convient). L'effacer d'abord (outil de dépannage sur clé
  USB, ou `diskpart` → `clean` sur un autre PC), puis recommencer.
- Dans le doute, fogx **s'arrête sans rien écrire** et liste les disques.

### Windows qui démarre depuis un autre disque (FogBackup 0.11.7)

Installé alors que plusieurs disques étaient branchés, Windows met parfois sa
**partition de démarrage (EFI) sur un autre disque** que C:. Tout marche…
jusqu'au jour où cet autre disque est changé ou effacé : le PC ne démarre
plus, alors que Windows est intact. Et une sauvegarde du disque de Windows
ne contient pas ce qui le fait démarrer.

FogBackup le détecte : bandeau jaune **Windows starts from another disk** sur
l'accueil, ligne « Windows starts from its own disk » en jaune, et, dans
**Back up**, la case **Include system partitions** décochée et grisée : seule
**C:** se sauvegarde (restaurable sur ce même disque seulement).

![Accueil : Windows démarre depuis un autre disque](screenshots/home-start-other-disk.png)

![Back up : partitions système grisées](screenshots/backup-start-other-disk.png)

**Repair startup…** (bouton du bandeau) donne au disque de Windows sa propre
partition de démarrage, en une minute, sans redémarrage imposé :

1. place : une partition EFI inutilisée du disque de Windows, sinon 200 à
   300 Mo d'espace libre, sinon C: réduite de 300 Mo ;
2. partition EFI FAT32 ;
3. fichiers de démarrage copiés, **dans la version que le BIOS de ce PC
   accepte** (celle d'où il vient de démarrer) ;
4. entrée « Windows Boot Manager » du BIOS dirigée vers le disque de Windows ;
5. **Restart now**, puis vérifier sur l'accueil : bandeau disparu, ligne verte.

L'autre disque garde ses fichiers : en cas d'échec, le PC démarre comme
avant. Conditions : UEFI, disque de Windows en GPT, BitLocker coupé.

| Confirmation | Fini |
| --- | --- |
| ![Repair startup : ce qui va être fait](screenshots/repair-startup.png) | ![Repair startup : fini, redémarrer](screenshots/repair-startup-done.png) |

**À la main, sans FogBackup** (administrateur) :

```bat
diskpart
  select disk <n° du disque de Windows>
  create partition efi size=300        (ou d'abord : select volume C, shrink desired=300)
  format quick fs=fat32 label=System
  assign letter=S
  exit
bcdboot C:\Windows /s S: /f UEFI
bcdedit /set {bootmgr} device partition=S:
```

Piège : `bcdboot` copie un `bootmgfw.efi` signé par le nouveau certificat
Microsoft (« PCA 2026 ») ; un BIOS qui ne le connaît pas le refuse **sans
message** et le PC part sur le réseau. Remplacer alors
`S:\EFI\Microsoft\Boot\bootmgfw.efi` et `S:\EFI\Boot\bootx64.efi` par le
`bootmgfw.efi` de l'ancienne partition EFI (ou d'un dossier
`C:\Windows\WinSxS\amd64_microsoft-windows-b..ore-bootmanager-efi_*`, signé
« PCA 2011 »). FogBackup le fait seul.

Autre piège : un disque **cloné** (même identifiant qu'un autre) est mis
**hors ligne** par Windows ; ses partitions sont illisibles et FOG
s'arrêterait. FogBackup le signale (« Disk N is offline ») : Gestion des
disques → clic droit sur le disque → **Online** (Windows lui donne un nouvel
identifiant), ou le débrancher.

### Windows

- **BitLocker désactivé** sur C: (le chiffrement de l'appareil aussi) : fogx
  ne sait pas lire un disque chiffré.
- Le démarrage rapide est coupé par FogBackup lui-même avant une sauvegarde.

## Lancer FogBackup

1. Prendre la dernière version sur le serveur FOG (réseau local seulement)
   avec **`Get-FogBackup.bat`** : double-clic, il télécharge `FogBackup.exe`,
   vérifie son empreinte avec `version.json` et le pose sur le Bureau. Le
   navigateur bloque les `.exe` ; le .bat ne passe pas par lui, et marque
   lui-même l'exe comme venant du réseau local, avec l'adresse du serveur
   (flux `Zone.Identifier` : `ZoneId=1`, `HostUrl=…`) : Windows ne le bloque
   pas, et FogBackup sait de quel serveur il vient. Le .bat lui-même se prend
   sur le serveur, à `http://192.0.2.10/fogbackup/Get-FogBackup.bat`
   (l'adresse du serveur y est déjà inscrite) ; le garder sur le Bureau ou
   une clé USB (si le Bureau est sur une partition de données, il survit aux
   restaurations). Le .bat et l'exe arrivent en HTTP simple sur le réseau
   local : le contrôle d'empreinte détecte un téléchargement abîmé, pas un
   fichier falsifié ; les mises à jour passent ensuite par HTTPS. Sans le
   .bat, en PowerShell (l'exe ne connaît alors pas son serveur : l'ajouter
   dans Settings, voir « Plusieurs serveurs FOG ») :

   ```powershell
   Invoke-WebRequest http://192.0.2.10/fogbackup/FogBackup.exe -OutFile $HOME\Desktop\FogBackup.exe
   ```

2. Double-clic, accepter la demande d'administrateur. La première fois,
   FogBackup **s'installe** dans `C:\Program Files\FogBackup\` (raccourcis
   dans le menu Démarrer et sur le Bureau, entrée dans Paramètres →
   Applications, d'où il se désinstalle ; ses réglages et ses clés sont
   gardés), se relance depuis là et efface la copie téléchargée. Ensuite il
   **se met à jour tout seul**, sans rien demander : à chaque lancement, et
   quand on choisit un autre serveur FOG, une version plus récente publiée
   sur ce serveur est téléchargée, vérifiée et installée, puis FogBackup se
   relance. Jamais de retour à une version plus ancienne ; si le
   téléchargement échoue, « Update failed, this version stays » et la
   version en place continue. Depuis la 0.11.8, un bandeau vert le dit
   ensuite sur l'accueil (« FogBackup was updated to … », ancienne version
   et serveur d'origine), jusqu'au clic sur **OK**.

   ![Accueil juste après une mise à jour](screenshots/home-updated.png)
3. La première fois sur ce PC, FogBackup ajoute et choisit le serveur d'où
   il a été téléchargé, sous le nom que ce serveur annonce : un message
   **FOG server added** ouvre **Settings** (un FogBackup publié pour votre
   serveur, voir [INSTALL.md](INSTALL.md), a aussi son adresse et son
   autorité de certificat intégrées). Coller la **clé d'accès** (elle
   commence par `fog_`) → **Save**. Elle est chiffrée par Windows pour ce PC
   seulement : sur un autre PC, il faut la saisir à nouveau. **Test
   connection** vérifie le tout. D'où vient la clé (créée une fois par
   serveur par celui qui l'a installé) :
   [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup). Un autre
   serveur, ou un FogBackup qui ne connaît pas son serveur : voir
   « Plusieurs serveurs FOG » plus bas.

![Écran Settings : serveurs FOG, adresse, autorité de certificat, clé d'accès](screenshots/settings.png)

Au premier lancement, avant la saisie de la clé : la dernière ligne de
l'accueil est rouge, et **Back up now** reste grisé tant qu'elle l'est.

![Accueil au premier lancement : clé d'accès absente](screenshots/home-first-start.png)

Le numéro de version est affiché en bas de la barre de gauche
(« FogBackup » suivi du numéro) et dans **Settings → About** (description,
auteur, liens vers le code source et vers ce guide). La pastille verte
« FOG server connected » confirme la liaison avec le serveur choisi.

## Plusieurs serveurs FOG

FogBackup peut travailler avec plusieurs serveurs FOG (un au bureau, un
emporté en déplacement, par exemple). **Settings** garde un profil par
serveur :

- **Add server**, puis un **Name** (affiché dans la barre de gauche),
  l'adresse (**FOG server address**, `https://192.0.2.20/fog`), et **Get
  from server** : FogBackup demande au serveur son autorité de certificat et
  affiche son **empreinte SHA-256** (« Trust this FOG server? »). N'accepter
  que si c'est la même que celle qu'affiche la commande `fogx-fingerprint`
  sur ce serveur. **Choose file…** (`.cer`, `.crt`, `.der`, `.pem`, voir
  [INSTALL.md §9.2](INSTALL.md#92-fogs-root-certificate)) reste en secours ;
  **Use built-in**, affiché seulement pour le serveur pour lequel FogBackup
  a été compilé, revient à l'autorité intégrée. Puis la **clé d'accès** de ce
  serveur (chaque serveur a ses clés), et **Save**.
- **Remove** retire le serveur des réglages de ce PC ; rien ne change sur le
  serveur.
- **Test connection** montre aussi une carte **Network start on this
  server** : si le serveur ne répond qu'aux PC qui ont une sauvegarde ou une
  restauration en attente, les PC qu'il sert en ce moment, les tâches en
  attente depuis plus d'un jour (plus servies), et les autres serveurs de
  démarrage réseau vus sur le réseau.
- Un FogBackup téléchargé depuis un autre serveur ajoute ce serveur de
  lui-même à son lancement (« FOG server added »), sous le nom que ce serveur
  annonce, une fois par serveur : un serveur retiré ensuite ne revient pas.

Dès deux serveurs, un sélecteur **FOG server** apparaît en bas de la barre
de gauche, avec une pastille par serveur : verte connecté, grise en cours de
vérification, orange sans clé d'accès sur ce PC, rouge clé refusée ou
serveur injoignable (l'infobulle précise). Sauvegardes, restaurations,
Trust FOG et les listes de l'accueil et de Restore portent sur le **serveur
choisi** ; Backups, PCs, Activity et Trash montrent tous les serveurs.
Changer de serveur garde l'écran affiché, relu pour ce serveur.

Avant de préparer toute opération, FogBackup vérifie que le PC n'a rien en
attente sur **un autre** serveur : les deux serveurs lui répondraient à son
prochain démarrage réseau. Si c'est le cas, **Task on another FOG server**
propose de l'annuler là-bas (il faut la clé de ce serveur) ; sinon rien
n'est préparé.

## L'accueil : le PC est-il prêt ?

![Accueil : dernière sauvegarde, disque de Windows, vérifications](screenshots/home.png)

La liste **Ready to back up** donne l'état du PC. Tout doit être vert (ou
jaune) pour sauvegarder.

| Ligne | Si elle est rouge |
| --- | --- |
| UEFI firmware | jaune seulement : PC en mode Legacy, la restauration sur un disque neuf n'est pas possible ; passer en UEFI dans le BIOS |
| Windows starts from its own disk | jaune seulement (0.11.7) : Windows démarre depuis un autre disque, seule C: se sauvegarde ; **Repair startup…** (voir « Windows qui démarre depuis un autre disque ») |
| Disk N is offline | jaune, n'apparaît qu'en cas de problème (0.11.7) : disque cloné ou hors ligne, voir la même section |
| BitLocker off | déchiffrer C: et attendre la fin |
| Fast startup off | jaune seulement : coupé automatiquement avant la sauvegarde |
| Hibernation off | jaune seulement : la mise en veille prolongée est coupée **pour de bon** au clic sur **Restart now** ; Windows supprime alors `hiberfil.sys` (souvent 10 à 30 Go), qui n'entre pas dans la sauvegarde (depuis la 0.6.4) |
| Network cable on the FOG network | brancher l'Ethernet. Rouge aussi si le câble mène à un autre réseau que celui du serveur FOG ; le Wi-Fi ne compte pas (le démarrage réseau passe par le câble). Le détail nomme la carte et son adresse |
| Network start available (UEFI IPv4) | activer le démarrage réseau UEFI dans le BIOS |
| Windows first in the boot order | jaune seulement : une entrée réseau passe avant Windows Boot Manager dans l'ordre de démarrage du BIOS, et chaque démarrage attend le réseau jusqu'à une minute. Mettre Windows Boot Manager en premier |
| Screen: HDMI on … | jamais rouge, information (depuis la 0.6.6) : prise et carte graphique de l'écran sous Windows. Les écrans de la sauvegarde s'affichent là où s'affiche le BIOS (FOS démarre en `nomodeset`). Jaune si l'écran est virtuel ou absent, ou si les écrans sont sur deux cartes graphiques : vérifier lequel montre le BIOS |
| Secure Boot | Secure Boot actif et FOG pas encore approuvé par ce PC sur le serveur choisi : bandeau « Trust FOG… » (voir plus bas) |
| FOG server reachable | serveur FOG choisi arrêté, ou mauvaise adresse dans Settings |
| Access key set | saisir la clé du serveur choisi dans Settings |

Exemple : un portable en Wi-Fi seulement. Le démarrage réseau passe par le
câble : la ligne est rouge et le détail dit pourquoi.

![Accueil : ligne du câble réseau rouge sur un PC en Wi-Fi seulement](screenshots/home-wifi-only.png)

Au-dessus, l'accueil montre la **dernière sauvegarde** de ce PC sur le
serveur choisi (**See backups** ouvre la liste) et, pendant 24 h,
l'**issue de la dernière opération** : vert (finie), rouge (échouée), ou
jaune si elle est restée en attente parce que Windows a redémarré sans passer
par le réseau (« **Restart and do it now** » pour la relancer, « **Cancel
it** » pour l'abandonner).

| Finie | En attente | Échouée |
| --- | --- | --- |
| ![Bandeau sauvegarde finie](screenshots/home-backup-finished.png) | ![Bandeau sauvegarde en attente](screenshots/home-backup-waiting.png) | ![Bandeau sauvegarde échouée](screenshots/home-backup-failed.png) |

Au milieu, le **disque de Windows** : une case par partition dans la barre,
avec la place occupée en teinte foncée et la place libre en teinte claire
(« Windows (C:) · 180 / 475 GB » : occupé / taille). Dessous, une ligne par
partition : numéro et nom, système de fichiers, taille, place occupée
(valeur, jauge, pourcentage) et **Backup** : « backed up » (toujours
sauvegardée) ou « never touched » (données, jamais lues sauf si on les
coche). Le survol d'une case donne le détail.

## Sauvegarder ce PC

![Ce qui se passe après chaque clic](img/timeline.svg)

![Écran Back up : partitions système, partitions de données, note](screenshots/backup.png)

1. **Back up now** (ou menu **Back up**). La sauvegarde va sur le serveur
   FOG choisi.
2. Laisser **Include system partitions** coché (cas normal). Décoché : C:
   seule, restaurable seulement sur le même disque.
3. **Partitions de données** (rare) : chacune est listée sous son nom et sa
   lettre (« Data (D:) »), **décochée**. La cocher l'ajoute à cette
   sauvegarde seulement (nom `-osdata-`) : sauvegarde bien plus grosse et plus
   longue (estimation affichée). Possible seulement avec « Include system
   partitions » et sur un disque GPT.
4. Une **note** facultative (« avant changement de SSD »…), puis **Restart
   and back up**.
5. FogBackup prépare FOG, puis **attend** « Ready to back up » : pas de
   compte à rebours (depuis la 0.6.3). Enregistrer son travail, puis
   **Restart now**. **Cancel**, quitter l'écran ou fermer FogBackup annule
   tout : la tâche et la sauvegarde encore vide, retirée de la liste (de même
   pour **Cancel it** sur l'accueil). Une sauvegarde déjà faite n'est jamais
   touchée.

   ![FOG préparé, en attente de Restart now](screenshots/backup-ready.png)

6. Le PC démarre sur le réseau, sauvegarde, puis revient seul sur Windows.
7. Rouvrir FogBackup : bandeau vert « Backup finished », la sauvegarde est
   dans **Backups**. Si les notifications sont en place, une notification
   arrive aussi (voir « Notifications »).

### Sauvegarder aussi une partition de données (rare)

Pour garder, exceptionnellement, l'état d'une partition de données du disque
de Windows avec le système (D:, F:…) : avant une intervention risquée, par
exemple. Ce n'est pas une sauvegarde de fichiers ; c'est la partition entière,
à une date.

- **À la sauvegarde** : cocher la partition (« Data (D:) ») dans **Back up**.
  La sauvegarde s'appelle `<pc>-osdata-<date>` ; son type, affiché dans la
  fenêtre de détail (et dans **Backups** quand elle n'a pas de note), est
  « Windows + boot + data ».

  ![Back up avec la partition de données cochée : estimation de la sauvegarde plus grosse](screenshots/backup-with-data.png)

- **À la restauration** : la partition n'est remise **que si on coche** « Also
  put back Data (D:)… » (Restore ou Restore another PC), avec une
  confirmation. Décochée, elle reste telle qu'elle est (même disque) ou est
  recréée vide (disque effacé). On peut donc toujours revenir au Windows de
  cette date sans toucher aux données d'aujourd'hui.
- Cochée, tout ce qui a changé sur la partition depuis la sauvegarde est
  perdu, et elle garde au moins sa taille d'origine : sur un disque plus
  petit, la restauration s'arrête (« disk too small ») sans rien écrire.

Exemple de vérification, avec un fichier de 10 Go sur D: :

| Étape | Résultat |
| --- | --- |
| Sauvegarde avec D: cochée | 20,8 Go sur le stockage (D: 9,9 Go : un gros fichier se compresse peu), 5 min |
| Dossier ajouté sur D: après la sauvegarde | repère pour la suite |
| Restauration, case décochée | C: et Recovery seulement ; D: non transférée, le dossier est **resté** |
| Restauration, case cochée (Restore another PC, depuis un autre PC) | C:, Recovery puis D: ; le dossier a **disparu**, le fichier de 10 Go est là |

## Quelle restauration ?

Trois questions suffisent ; les deux sections suivantes détaillent chaque branche.

![Quelle restauration : trois questions](img/restore-choice.svg)

## Restaurer ce PC (Windows démarre encore)

Pour revenir à l'état d'une sauvegarde : mise à jour ratée, virus, Windows
abîmé.

![Écran Restore : sauvegarde à restaurer et comparaison avant/après](screenshots/restore.png)

1. **Restore** → choisir la sauvegarde (date). La liste montre les six
   sauvegardes les plus récentes de ce PC sur le serveur choisi, sans les
   copies réduites (`-small`) ; elle est relue à chaque ouverture de
   l'écran. Une sauvegarde choisie ailleurs (**Restore this PC…** dans la
   fenêtre de détail) est présélectionnée ; si elle n'est pas dans la liste,
   un avertissement demande de vérifier le choix. **Restore another PC…**,
   en haut à droite, ouvre l'autre restauration.
2. Lire la comparaison avant/après, cocher la confirmation (« I understand
   that Windows goes back to … »), **Restart and restore**.

   ![Confirmation de restauration cochée](screenshots/restore-confirmed.png)

3. FogBackup prépare FOG, puis **attend** : bandeau rouge « Windows on this
   PC will be replaced » avec la date de la sauvegarde, et bouton rouge
   **Restart and restore**. Pas de compte à rebours : rien
   ne se passe sans ce clic. Enregistrer son travail, puis cliquer.

   ![Restauration préparée : Restart and restore](screenshots/restore-ready.png)

4. Le PC redémarre sur le réseau, restaure C: et les partitions de démarrage,
   puis revient sur Windows. **D: n'est pas touchée.**

Erreur de manipulation : **Cancel**, quitter l'écran ou fermer FogBackup
annule la restauration (la tâche est retirée de FOG). Le démarrage réseau
n'est programmé qu'au clic sur **Restart and restore** : un redémarrage de
Windows sans ce clic (mise à jour, menu Démarrer) revient sur Windows, et la
tâche est annulée. Si l'accueil montre une restauration en attente,
**Restart and do it now** redemande confirmation en nommant la sauvegarde.

Sauvegarde `-osdata-` : une case **Also put back Data (D:) as it was on …**,
décochée, apparaît. La cocher remet aussi la partition de données dans l'état
de la sauvegarde : tout ce qui y a changé depuis est perdu (la confirmation
le dit). Décochée, D: reste telle qu'elle est.

## Restaurer un autre PC (disque changé, PC qui ne démarre plus)

Se fait depuis **n'importe quel PC qui marche** et qui a FogBackup, sur le
serveur FOG choisi.

![Restore another PC : PC à restaurer et sauvegarde](screenshots/restore-other.png)

1. **Restore another PC** → **PC to restore** → **Backup** (une sauvegarde
   `-os-`).
2. Selon le cas :
   - **même disque**, Windows abîmé : ne rien cocher ;
   - **disque neuf ou à effacer** : cocher **The disk was replaced or wiped**
     et la confirmation (bandeau rouge). Tout le disque est effacé, puis
     reconstruit ; D: est recréée **vide** ;
   - **disque plus petit** : cocher aussi **The new disk is smaller than the
     old one** (voir plus bas) ;
   - sauvegarde `-osdata-` : **Also put back … from the backup** remet aussi
     la partition de données (confirmation rouge). Décochée, elle reste
     intacte, ou est recréée vide sur un disque effacé. Cochée, elle garde au
     moins sa taille d'origine : le disque doit être assez grand.
3. **Prepare the restore**.

   ![Restore another PC sur un disque neuf plus petit : effacement et copie réduite cochés](screenshots/restore-other-new-disk.png)

4. Sur le PC à restaurer, si Windows y démarre encore : FogBackup → accueil
   → **Restart and do it now** (pas de touche à presser). Sinon : câble
   branché, allumer, **F12** au logo (HP, Dell), choisir l'entrée **IPv4**.
5. La carte de progression suit tout : attente du PC, préparation du disque,
   écriture (pourcentage, Go, temps restant), puis « Restore finished ». Le PC
   redémarre seul sur Windows.

Un disque plus grand se répartit tout seul : C: et D: grandissent au prorata
de leurs tailles d'origine (C: prend toute la place s'il n'y avait pas de
D:). La partition de récupération de Windows (WinRE) suit.

Si l'écran est fermé puis rouvert pendant l'opération, il se rouvre de
lui-même sur le PC en cours de restauration.

### Un PC que FOG ne connaît pas encore : New PC…

Le serveur FOG ne répond qu'aux PC qui ont une tâche en attente : un PC qu'il
n'a jamais vu (neuf, ou connu d'un autre serveur seulement) doit d'abord être
inscrit :

1. **Restore another PC** → **New PC…** (à côté de **PC to restore**) : la
   carte « Register a PC that FOG does not know yet » s'ouvre.
2. Sur ce PC : câble branché, allumer, **F12** au logo, choisir le réseau
   (**IPv4**). Le serveur ne lui répond pas encore : le PC passe à son
   disque ou s'arrête, c'est normal.
3. Dans la minute, il apparaît dans la liste (adresse MAC, firmware, heure,
   nombre de tentatives ; demandes des 15 dernières minutes, mise à jour
   toute seule). Le choisir. Si FOG le connaît déjà (sans tâche), il est
   simplement sélectionné. Si un autre serveur des réglages le connaît, son
   nom et son profil de démarrage réseau sont repris.
4. Vérifier le nom (**Name in FOG**, 15 caractères : lettres, chiffres,
   tirets), puis **Register**.
5. Choisir la sauvegarde (cocher **The disk was replaced or wiped** pour un
   disque neuf), **Prepare the restore**, et redémarrer le PC sur le réseau.

![New PC… : un PC inconnu vu sur le réseau, à inscrire](screenshots/restore-other-new-pc.png)

### Disque plus petit : la copie réduite

La sauvegarde est faite pour la taille du disque d'origine. Pour un disque
plus petit, le serveur fabrique une **copie réduite** (`…-small`), sans
toucher au PC :

1. Cocher **The new disk is smaller than the old one** : FogBackup dit si la
   copie existe déjà.
2. Sinon, il affiche la commande à lancer sur le serveur FOG :
   `ssh <compte d'administration>@192.0.2.10`, puis
   `sudo fogx-shrink <nom de la sauvegarde>`.
3. La barre suit la fabrication (20 à 25 min) ; on peut fermer FogBackup.
   Si les notifications sont en place, l'une d'elles annonce que la copie est
   prête ; FogBackup la sélectionne seul.
4. Puis **Prepare the restore**, comme plus haut.

## Scénario type : changer le disque d'un PC

1. Sur le PC, avec FogBackup : vérifier l'accueil (tout vert), **Back up
   now** → **Restart and back up**.
2. Récupérer à part les fichiers de l'utilisateur qui sont sur D: (ou
   ailleurs) : FogBackup ne les sauvegarde pas.
3. Éteindre, poser le nouveau disque.
4. Sur un autre PC qui a FogBackup : **Restore another PC** → ce PC → la
   sauvegarde du jour → **The disk was replaced or wiped** (+ « smaller » si
   le disque est plus petit) → **Prepare the restore**.
5. Sur le PC : F12 → IPv4. Il revient seul sur Windows.
6. Remettre les fichiers de l'utilisateur.

## Secure Boot : faire approuver FOG (une fois par PC)

Avec Secure Boot actif, le PC n'accepte FOG qu'après avoir enregistré sa clé.
L'accueil le signale : « Secure Boot is on: this PC must trust FOG once ».
Chaque serveur FOG signe avec sa propre clé : avec plusieurs serveurs, c'est
une fois par PC **et par serveur** (l'accueil le redemande quand on choisit
un autre serveur).

![Accueil : Secure Boot actif, FOG pas encore approuvé](screenshots/home-secure-boot.png)

1. **Trust FOG…** → **Prepare** → se mettre devant l'écran du PC →
   **Restart now**.

   | Avant | Préparé |
   | --- | --- |
   | ![Trust FOG : les étapes](screenshots/trust.png) | ![Trust FOG préparé : Restart now](screenshots/trust-ready.png) |

2. Le PC démarre sur le réseau et affiche le **menu FOG** : flèches jusqu'à
   **Enroll Secure Boot Key (MOK attended setup)**, Entrée.
3. Écran bleu **Perform MOK management** : appuyer sur une touche **dans les
   10 secondes**.
4. **Enroll key from disk** → la dernière entrée **iPXE** → **MOK.der**.
5. Facultatif : **View key 0** doit montrer « FOG Secure Boot CA ».
6. **Continue** → **Yes** → **Reboot**. Windows redémarre.
7. Rouvrir FogBackup : **Yes, it is done**. La ligne Secure Boot passe au
   vert.

![Secure Boot : les écrans de l'enregistrement de la clé](img/secure-boot.svg)

Écran manqué : **Start again…** sur l'accueil. Ensuite, sauvegardes et
restaurations se font Secure Boot actif, sans rien de plus.

## L'écran PCs : tous les PC d'un coup d'œil

![Écran PCs : une carte par PC, une sauvegarde en cours en premier](screenshots/pcs.png)

Menu **PCs**. Pas besoin d'ouvrir l'interface web de FOG pour savoir où en
est un PC. Une carte par PC connu de FOG, sur **tous les serveurs** des
réglages, ceux qui ont une opération en cours en premier :

- **l'état** : opération en cours avec sa barre en direct (Go copiés, temps
  restant), ou issue de la dernière (« Restored », « Backed up »,
  « … failed », date et durée), avec le serveur qui l'a menée ;
- **les repères** : « This PC », « Secure Boot: trusts FOG », profil de
  démarrage réseau (« Network start: … ») ; avec plusieurs serveurs,
  « Known to … » (les serveurs qui ont ce PC) et, quand son nom change d'un
  serveur à l'autre, « Also named … » ;
- **ses sauvegardes** : les cinq plus récentes avec date, type (« Windows +
  boot », « Windows + boot + data », « Windows only », « Smaller disk ») et
  taille ; avec plusieurs serveurs, une étiquette de trois lettres par
  serveur (le début de son nom : « OFF », « TRA ») : verte présente, bleue
  sauvegarde, copie ou remise en cours, orange copie échouée, grise barrée dans la
  corbeille, estompée quand le serveur est injoignable. Un clic ouvre la
  **fenêtre de détail** de la sauvegarde ;
- **le bouton** : **Restore this PC…** sur la carte du PC où l'on travaille
  (ouvre Restore), **Restore this PC from another…** sur les autres (ouvre
  Restore another PC déjà réglé sur ce PC). Il est grisé pendant une
  opération, ou quand le serveur choisi n'a aucune sauvegarde de ce PC
  (choisir un autre serveur, ou y copier d'abord une sauvegarde).

Un PC est reconnu par sa carte réseau (adresse MAC) sur tous les serveurs :
une seule carte, même s'il porte des noms différents. Une sauvegarde est
rattachée à un PC par son nom (l'un des noms du PC sur n'importe quel
serveur, ou, pour le PC où l'on travaille, son nom Windows), ou parce qu'une
tâche de ce PC l'a utilisée ; une copie réduite suit son original. Celles qui
ne vont à aucun PC sont listées dans une carte « Not linked to a PC » : le
total en haut compte tout. Un serveur illisible est signalé en haut
(« … can't be read: this PC has no access key for it », ou « … is not
reachable »). L'écran se met à jour tout seul.

## Liste des sauvegardes, copies et corbeille

**Backups** liste les sauvegardes de tous les serveurs, les plus récentes en
haut : le PC (« This PC » pour le vôtre), la date et la note (ou le type
s'il n'y a pas de note : « Windows + boot », « Windows + boot + data »,
« Windows only », « Smaller disk »), la taille, et **une colonne par serveur
FOG** des réglages :

- **Stored** ;
- **Backing up…** : la sauvegarde est en cours d'écriture sur ce serveur ;
- **+ Copy here** : copier la sauvegarde vers ce serveur (grisé si ce
  serveur ne peut pas recevoir de copies) ;
- **Copying N %** ou **Checking N %**, avec une barre (**Waiting…** avant
  le début) ;
- **Copy failed** ;
- **In trash** ;
- « — » : absente de ce serveur, ou serveur illisible.

« target » marque le serveur choisi, où vont les nouvelles sauvegardes.
Filtre en haut : **All**, **By PC** (avec le PC à montrer), **This PC** (par
défaut). **Trash (N)** et **Refresh** en haut à droite.

![Écran Backups avec deux serveurs : présente, copie en cours, copie échouée, dans la corbeille](screenshots/backups.png)

### La fenêtre de détail

Un clic sur une sauvegarde (dans Backups ou PCs) ouvre sa **fiche** dans une
fenêtre à part, posée à droite de FogBackup (ensuite, là où on l'a
déplacée) : PC, date, note, taille, type et nom, puis une carte par serveur
avec son état et ce qu'on peut y faire :

- présente : **Restore this PC…** (votre PC : ouvre Restore sur cette
  sauvegarde) ou **Restore…** (un autre PC : ouvre Restore another PC réglé
  sur ce PC) ; les deux choisissent d'abord ce serveur. **Move to trash…** ;
- absente de ce serveur : **+ Copy here** (« from …, each file checked ») ;
- copie en cours : barre et temps restant, **Cancel copy** ;
- copie échouée : la raison, **Retry** ou **Discard** ;
- dans la corbeille : **Put back**, avec les jours restants ;
- en cours de sauvegarde : rien tant que la sauvegarde n'est pas finie.

La fenêtre suit la sauvegarde choisie et se ferme quand on change d'écran.

![Fenêtre de détail : une carte par serveur, avec ses actions](screenshots/backup-details.png)

### Copier vers un autre serveur

**+ Copy here** copie une sauvegarde vers un autre serveur FOG (depuis le
serveur choisi s'il l'a, sinon depuis le premier qui l'a). Le serveur qui
reçoit copie lui-même les fichiers et relit chacun pour le comparer à
l'original avant que la copie puisse être restaurée ; rien n'est jamais
écrasé, et l'original n'est jamais modifié. Compter quelques minutes par
10 Go. Une sauvegarde dans la corbeille du serveur qui reçoit n'est pas
recopiée : la remettre en place.

### Activity

**Activity** montre ce qui se passe sur tous les serveurs, en trois
sections :

- **In progress** : sauvegardes, restaurations, étapes Secure Boot, copies,
  mises à la corbeille et remises en place, avec le serveur, le pourcentage
  et le temps restant ; **Cancel** arrête une tâche ou une copie ;
- **Needs attention** (seulement s'il y a quelque chose) : copies échouées,
  avec **Retry** ou **Discard** ;
- **Recent** : les dernières opérations finies (sauvegardée, restaurée,
  copiée, mise à la corbeille, remise en place, supprimée).

La pastille du menu compte les opérations en cours.

![Écran Activity : en cours, à traiter, récent](screenshots/activity.png)

### Corbeille

**Supprimer une sauvegarde** : dans sa fiche, **Move to trash…** sur un
serveur. Elle va dans la **corbeille de ce serveur seulement** et y reste
30 jours ; les autres serveurs gardent leur copie. Refusé si la sauvegarde
est protégée dans FOG ou utilisée (sauvegarde, restauration ou copie en
cours). Pour la plus récente d'un PC, une deuxième confirmation est
demandée.

L'écran **Trash** (bouton **Trash (N)** en haut de Backups et d'Activity)
liste, pour chaque sauvegarde, son PC, sa date, son serveur, sa taille et
quand elle sera effacée pour de bon (« in N days »). Un filtre montre un
serveur à la fois quand plusieurs ont une corbeille. **Put back** la remet
sur le même serveur, avec son nom et sa note ; **Delete now…** l'efface tout
de suite, après confirmation (irréversible). Garder au moins la dernière
sauvegarde **restaurée avec succès** une fois.

![Écran Trash : sauvegardes mises de côté, jours restants, Put back et Delete now](screenshots/trash.png)

Ne jamais effacer à la main un dossier du stockage des images.

## Loin du serveur : restaurer sans serveur (FogBackup 0.12.0)

Loin du serveur FOG, ou serveur en panne : la restauration se fait depuis un
lecteur branché au PC, sans réseau. Il faut deux choses, préparées **avant**
de partir :

1. **La sauvegarde sur un lecteur** : un SSD USB (exFAT ou NTFS), ou un autre
   disque interne du PC à restaurer (jamais celui de Windows). Dans la fiche
   de la sauvegarde, **Copy to drive…** sur un serveur qui l'a, puis choisir
   le lecteur. Les lecteurs qui ne conviennent pas sont grisés, avec la
   raison (disque de Windows, clé Ventoy, BitLocker, FAT32, place…). La copie
   pour un disque plus petit suit, si elle existe. Chaque fichier est relu
   sur le lecteur et vérifié ; la copie se suit dans **Activity** et arrive
   dans `FogBackups\` sur le lecteur. Une copie interrompue reprend là où
   elle s'était arrêtée. Ensuite, le dossier peut être déplacé ou renommé
   librement (jusqu'à 3 niveaux de dossiers sous la racine) : FogBackup
   Rescue comme FogBackup le retrouvent par son contenu. Dans **Backups**,
   la colonne **Local** met une pastille verte en face de chaque sauvegarde
   qui a une copie sur un lecteur du PC ; un clic sur la pastille ouvre son
   dossier.
2. **FogBackup Rescue sur une clé Ventoy** : `FogBackup_Rescue.iso`, à prendre
   sur un serveur (`http://<serveur>/fogbackup/FogBackup_Rescue.iso`) et à
   déposer dans un dossier de la clé, avec FogBackup NetBoot (voir
   [../rescue/README.md](../rescue/README.md), en anglais).

![Copy to drive : choix du lecteur](screenshots/copy-to-drive.png)

Pour restaurer : brancher la clé Ventoy **et** le lecteur de la sauvegarde,
démarrer le PC sur la clé, choisir FogBackup Rescue (« Boot in normal mode »).
Le menu liste les sauvegardes trouvées, la plus récente en tête ; il choisit
le disque à restaurer (celui de la sauvegarde, sinon le seul disque vierge,
sinon il demande), vérifie tous les fichiers avant d'écrire, et demande deux
confirmations s'il faut effacer un disque. À la fin : Entrée, puis retirer les
clés pendant le redémarrage. Secure Boot peut rester actif.

## Vérifier qu'une restauration a bien remplacé le disque C

Le journal de Windows est sur C:, donc dans la sauvegarde :

```powershell
Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Microsoft-Windows-Kernel-General'; Id=12,13; StartTime=(Get-Date).AddDays(-1)} | Sort-Object TimeCreated | Format-Table TimeCreated, Id -AutoSize
```

Le dernier arrêt (13) doit être celui d'**avant la sauvegarde**, suivi
directement du démarrage (12) d'après la restauration. Plus simple : poser
un fichier témoin sur C: après la sauvegarde ; il doit avoir disparu.

## Notifications

Facultatives. Si le relais de notifications est installé (voir
[notify/README.md](../notify/README.md)), le début (⏳), la fin (✅) et
l'échec (❌) des sauvegardes, restaurations et copies réduites sont envoyés au
service de notifications choisi (téléphone, messagerie…). Rien à régler par
PC.

## Si quelque chose bloque

Quand un PC n'atteint pas FOG, suivre son chemin : l'étape qui échoue dit
où chercher (câble et firmware, DHCP, TFTP, tâche).

![Démarrage réseau : comment un PC atteint FOG](img/network-boot.svg)

| Symptôme | Que faire |
| --- | --- |
| « Back up now » grisé | une ligne rouge sur l'accueil : la corriger |
| Le PC redémarre sous Windows sans sauvegarder | accueil : bandeau jaune « waiting » → **Restart and do it now** ; sinon vérifier le démarrage réseau UEFI IPv4 dans le BIOS |
| Le PC ne démarre pas sur le réseau (F12) | câble ? démarrage réseau UEFI activé ? choisir **IPv4**, pas IPv6. Le serveur ne répond pas à un PC sans tâche : lancer d'abord l'opération depuis FogBackup ; un PC que FOG ne connaît pas : **New PC…** |
| « Task on another FOG server » | ce PC a déjà une sauvegarde, une restauration ou une étape Secure Boot en attente sur un autre serveur : **Yes** l'annule là-bas et continue ici ; sans la clé de ce serveur sur ce PC, l'annuler d'abord sur ce serveur |
| « … can't be read: this PC has no access key for it » (PCs, Backups, fiche) | saisir la clé de ce serveur dans Settings, ou retirer le serveur des réglages |
| « Update failed, this version stays » | la version en place continue ; la mise à jour est retentée au lancement suivant et au prochain changement de serveur |
| « udhcpc: no lease », puis « Failed to get an IP via DHCP! » à l'écran (FOS) | le PC n'a plus de réseau : rien n'a été écrit, la tâche attend toujours. Éteindre le PC (secteur débranché 10 s), relancer. Si même le démarrage réseau n'aboutit plus, voyants allumés : redémarrer le **switch** réseau (cas déjà vu avec un petit switch de bureau qui ne relayait plus le port du PC). Si le serveur a la pause de démarrage de 10 s (voir [INSTALL.md](INSTALL.md)), « Sleeping 10 seconds… » à l'écran est normal |
| « Verification failed: Security Policy Violation » à l'écran | Secure Boot actif et FOG pas approuvé (par ce PC, pour ce serveur) : **Trust FOG** |
| « this disk does not match the backup » à l'écran | autre disque ou Windows réinstallé : rien n'a été écrit. Recommencer avec **The disk was replaced or wiped** |
| Le PC ne démarre plus après avoir changé ou débranché un disque qui n'était **pas** celui de Windows | sa partition de démarrage était sur ce disque : le remettre, démarrer, puis **Repair startup…** ; sinon procédure manuelle (« Windows qui démarre depuis un autre disque ») depuis une clé WinPE |
| « disk too small » à l'écran | disque plus petit : copie réduite |
| « this PC has N internal disks and nothing says which one holds Windows » | PC à plusieurs disques sauvegardé sans FogBackup 0.5.3 ou plus récent : relancer l'opération depuis FogBackup sur le PC. Rien n'a été lu ni écrit |
| « the Windows disk of this PC (fogx_disk=…) is not here » | disque de Windows absent, remplacé par un disque déjà utilisé, ou reformaté : l'effacer (il sera pris comme seul disque vierge), ou relancer FogBackup sur le PC. Rien n'a été écrit |
| « several disks carry the id… » | deux disques clonés portent le même identifiant : débrancher le clone le temps de l'opération |
| Écran noir après le téléchargement (ASUS X201EP…) | firmware qui refuse l'iPXE récent : voir « Special PCs » dans [INSTALL.md](INSTALL.md#11-special-pcs-and-firmware-pitfalls) |
| Après une restauration sur disque neuf, le PC ne trouve pas Windows | rare : fogx recrée l'entrée de démarrage ; sinon F12 → Windows Boot Manager, ou un outil de dépannage sur clé USB capable de démarrer un Windows installé |
| Une restauration préparée ne doit plus avoir lieu | **Cancel the prepared restore** (Restore another PC), **Cancel** dans Activity, ou **Cancel it** sur l'accueil du PC |
| FogBackup refuse la clé | clé recopiée incomplètement, émise sur un autre serveur, ou désactivée dans FOG : en émettre une nouvelle, voir [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup) |

## Ce qu'il ne faut pas faire

- Cocher « The disk was replaced or wiped » pour un PC dont on veut garder
  D: : tout le disque est effacé.
- Remettre les clés Secure Boot d'usine dans le BIOS.
- Activer les options PXE du serveur DHCP du réseau (box du fournisseur
  d'accès, NAS, routeur), ou ajouter un second serveur DHCP : c'est le proxy
  DHCP du serveur FOG qui sert le démarrage réseau.
- Effacer à la main les dossiers du stockage des images.
- Modifier les arguments d'un hôte dans FOG (`fogx=os`, `fogx_pxe=`…) sans
  savoir ce qu'ils font : FogBackup les gère.

## Annexe : sans FogBackup, depuis l'interface FOG

Pour un cas que FogBackup ne couvre pas, tout reste faisable dans l'interface
web de FOG (`https://192.0.2.10/fog/management`) :

1. **Hosts** : le PC (inscrit par FogBackup, ou par « Quick Registration »
   dans le menu FOG). Ses **Host Kernel Arguments** pilotent fogx :
   `fogx=os` (sauvegarde Windows + démarrage), `fogx_wipe=1` (effacer le
   disque à la prochaine restauration, retiré seul ensuite),
   `fogx_data=<GUID>` (ajouter cette partition de données à la prochaine
   sauvegarde) et `fogx_restore_data=1` (la remettre à la prochaine
   restauration), tous deux retirés seuls ensuite, `fogx_disk=<id>`
   (disque de Windows, permanent, posé par FogBackup : `Get-Disk | select
   Number, Guid` sous Windows, en minuscules sans accolades), `fogx_force=1`
   (accepter des GUID différents, disque cloné), `fogx_pxe=secureboot`
   (démarrage réseau signé).
2. **Images** → Create New Image : type **Multiple Partition Image - Single
   Disk (Not Resizable)**, partitions **Everything** (fogx), ou **Partition N
   only** (C: seule, natif FOG). Jamais « Resizable » sur un PC qui a une
   partition de données : FOS la réduirait.
3. Fiche de l'hôte → **Host Image** = l'image → **Update** (attendre la
   notification verte) → **Basic Tasks** → Capture ou Deploy.
4. Démarrer le PC sur le réseau (F12 → IPv4). Suivi : Tasks → Active Tasks.

**Mode debug** (cocher « Schedule as debug task » en créant la tâche) : FOS
s'arrête sur une invite de commandes. `lsblk -o NAME,SIZE,FSTYPE,LABEL`
montre les disques, `fog` lance la tâche pas à pas, `reboot` abandonne.
