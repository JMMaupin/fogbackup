# Guide d'utilisation : sauvegarder et restaurer Windows avec FogBackup

*English version: [GUIDE.md](GUIDE.md).*

Pour FogBackup 0.11.2, fogx et FOG 1.6.1. Présentation du projet :
[README.md](../README.md) ; organisation de l'ensemble (en anglais) :
[ARCHITECTURE.md](ARCHITECTURE.md) ; installation du serveur : [INSTALL.md](INSTALL.md) ;
détails techniques de l'extension : [fos-extension/README.md](../fos-extension/README.md).

Dans ce guide, `192.0.2.10` désigne l'adresse de votre serveur FOG : la
remplacer par la vôtre. Les captures d'écran viennent du mode démo de
FogBackup (`FogBackup.exe --demo`) : un PC fictif « OFFICE-PC » et des
sauvegardes fictives, pour montrer chaque écran sans vrai réseau. L'interface
de FogBackup est en anglais ; ses libellés sont cités tels quels.

## Le principe

**FogBackup** est une application Windows portable. Elle prépare le serveur
FOG, fait redémarrer le PC sur le réseau et suit l'opération jusqu'au bout.
C'est **FOS**, le petit Linux de FOG chargé par le réseau, qui lit ou écrit
le disque pendant que Windows est arrêté, avec l'extension **fogx**.

Ce qui est sauvegardé : **Windows (C:) et ses partitions de démarrage**
(EFI, MSR, Recovery). Ce qui ne l'est pas, sauf demande : les **partitions de
données** (D: et autres), ni lues à la sauvegarde, ni écrasées à une
restauration sur le même disque. Les fichiers de l'utilisateur se sauvegardent
à part (logiciel de sauvegarde de fichiers, copie manuelle…). Exception,
rare : une partition de données du disque de Windows peut être ajoutée à
**une** sauvegarde (voir « Sauvegarder ce PC »).

Une sauvegarde est une **image datée** sur le stockage du serveur FOG : on
garde l'historique et on choisit la date à restaurer.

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
  (portable sans prise : adaptateur USB compatible PXE).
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

### Windows

- **BitLocker désactivé** sur C: (le chiffrement de l'appareil aussi) : fogx
  ne sait pas lire un disque chiffré.
- Le démarrage rapide est coupé par FogBackup lui-même avant une sauvegarde.

## Lancer FogBackup

1. Prendre la dernière version sur le serveur FOG (réseau local seulement)
   avec **`Get-FogBackup.bat`** : double-clic, il télécharge `FogBackup.exe`,
   vérifie son empreinte (`version.json`) et le pose sur le Bureau. Le
   navigateur bloque les `.exe` ; le .bat, non (un fichier
   téléchargé par PowerShell n'a pas la marque « vient d'Internet »). Le
   .bat lui-même se prend sur le serveur, à
   `http://192.0.2.10/fogbackup/Get-FogBackup.bat` (l'adresse du serveur y
   est déjà inscrite) ; le garder sur le Bureau ou une clé USB (si le Bureau est sur une partition de
   données, il survit aux restaurations). Sans le .bat, en PowerShell :

   ```powershell
   Invoke-WebRequest http://192.0.2.10/fogbackup/FogBackup.exe -OutFile $HOME\Desktop\FogBackup.exe
   ```

2. Double-clic, accepter la demande d'administrateur. La première fois,
   FogBackup **s'installe** dans `C:\Program Files\FogBackup\` (raccourcis
   dans le menu Démarrer et sur le Bureau, entrée dans Paramètres →
   Applications, d'où il se désinstalle ; ses réglages et ses clés sont
   gardés), se relance depuis là et efface la copie téléchargée. Ensuite il
   **se met à jour tout seul** : à chaque lancement, et quand on choisit un
   autre serveur FOG, une version plus récente publiée sur ce serveur est
   téléchargée, vérifiée et installée, puis FogBackup se relance. Jamais de
   retour à une version plus ancienne.
3. La première fois sur ce PC : **Settings** → coller la **clé d'accès**
   (elle commence par `fog_`) → **Save**. Elle est chiffrée par Windows pour
   ce PC seulement : sur un autre PC, il faut la saisir à nouveau. Si
   FogBackup a été publié pour votre serveur (voir [INSTALL.md](INSTALL.md)),
   l'adresse du serveur (`https://192.0.2.10/fog`) et son autorité de
   certificat sont déjà réglées ; sinon, les saisir dans le même écran.
   Pour **un autre serveur FOG** que celui pour lequel FogBackup a été
   publié : son adresse, son autorité de certificat (**Choose file…**, voir
   [INSTALL.md §9.2](INSTALL.md#92-fogs-root-certificate)) et sa propre clé ;
   **Use built-in** revient à l'autorité intégrée à FogBackup.
   **Test connection** vérifie le tout. D'où vient la clé (créée une fois par
   celui qui a installé le serveur FOG) :
   [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup).

![Écran Settings : serveur, autorité de certificat, clé d'accès](screenshots/settings.png)

Au premier lancement, avant la saisie de la clé : la dernière ligne de
l'accueil est rouge, et **Back up now** reste grisé tant qu'elle l'est.

![Accueil au premier lancement : clé d'accès absente](screenshots/home-first-start.png)

Le numéro de version est affiché en bas du menu (« FogBackup 0.11.2 ») et
dans **Settings → About** (description, auteur, liens vers le code source et
vers ce guide). La pastille verte « FOG server connected » confirme la
liaison.

## L'accueil : le PC est-il prêt ?

![Accueil : dernière sauvegarde, disque de Windows, vérifications](screenshots/home.png)

La liste **Ready to back up** donne l'état du PC. Tout doit être vert (ou
jaune) pour sauvegarder.

| Ligne | Si elle est rouge |
| --- | --- |
| UEFI firmware | PC en mode Legacy : passer en UEFI dans le BIOS |
| Secure Boot | Secure Boot actif et FOG pas encore approuvé : bandeau « Trust FOG… » (voir plus bas) |
| BitLocker off | déchiffrer C: et attendre la fin |
| Fast startup off | jaune seulement : coupé automatiquement avant la sauvegarde |
| Hibernation off | jaune seulement : la mise en veille prolongée est coupée **pour de bon** au clic sur **Restart now** ; Windows supprime alors `hiberfil.sys` (souvent 10 à 30 Go), qui n'entre pas dans la sauvegarde (depuis la 0.6.4) |
| Network cable on the FOG network | brancher l'Ethernet. Rouge aussi si le câble mène à un autre réseau que celui du serveur FOG ; le Wi-Fi ne compte pas (le démarrage réseau passe par le câble). Le détail nomme la carte et son adresse |
| Network start available (UEFI IPv4) | activer le démarrage réseau UEFI dans le BIOS |
| Screen: HDMI on … | jamais rouge, information (depuis la 0.6.6) : prise et carte graphique de l'écran sous Windows. Les écrans de la sauvegarde s'affichent là où s'affiche le BIOS (FOS démarre en `nomodeset`). Jaune si l'écran est virtuel ou absent, ou si les écrans sont sur deux cartes graphiques : vérifier lequel montre le BIOS |
| FOG server reachable | serveur FOG arrêté, ou mauvaise adresse dans Settings |
| Access key set | saisir la clé dans Settings |

Exemple : un portable en Wi-Fi seulement. Le démarrage réseau passe par le
câble : la ligne est rouge et le détail dit pourquoi.

![Accueil : ligne du câble réseau rouge sur un PC en Wi-Fi seulement](screenshots/home-wifi-only.png)


Au-dessus, l'accueil montre la **dernière sauvegarde** et, pendant 24 h,
l'**issue de la dernière opération** : vert (finie), rouge (échouée), ou
jaune si elle est restée en attente parce que Windows a redémarré sans passer
par le réseau (« **Restart and do it now** » pour la relancer, « **Cancel
it** » pour l'abandonner).

| Finie | En attente | Échouée |
| --- | --- | --- |
| ![Bandeau sauvegarde finie](screenshots/home-backup-finished.png) | ![Bandeau sauvegarde en attente](screenshots/home-backup-waiting.png) | ![Bandeau sauvegarde échouée](screenshots/home-backup-failed.png) |

Au milieu, le **disque de Windows** : une case par partition dans la barre,
avec la place occupée en teinte foncée et la place libre en teinte claire
(« 613.5 / 688.5 GB »). Dessous, une ligne par partition : numéro et nom,
système de fichiers, taille, place occupée (valeur, jauge, pourcentage) et
**Backup** : « backed up » (toujours sauvegardée) ou « never touched »
(données, jamais lues sauf si on les coche). Le survol d'une case donne le
détail.

## Sauvegarder ce PC

![Ce qui se passe après chaque clic](img/timeline.svg)

![Écran Back up : partitions système, partitions de données, note](screenshots/backup.png)

1. **Back up now** (ou menu **Back up**).
2. Laisser **Include system partitions** coché (cas normal). Décoché : C:
   seule, restaurable seulement sur le même disque.
3. **Partitions de données** (rare) : chacune est listée sous son nom et sa
   lettre (« NVME (F:) »), **décochée**. La cocher l'ajoute à cette
   sauvegarde seulement (nom `-osdata-`) : sauvegarde bien plus grosse et plus
   longue (estimation affichée). Possible seulement avec « Include system
   partitions » et sur un disque GPT.
4. Une **note** facultative (« avant changement de SSD »…), puis **Back up**.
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
  La sauvegarde s'appelle `<pc>-osdata-<date>`, son badge dans **Backups**
  est « Windows + boot + data ».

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

1. **Restore** → choisir la sauvegarde (date).
2. Lire la comparaison avant/après, cocher la confirmation, **Restore**.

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

Sauvegarde `-osdata-` : une case **Also put back NVME (F:)…**, décochée,
apparaît. La cocher remet aussi la partition de données dans l'état de la
sauvegarde : tout ce qui y a changé depuis est perdu (la confirmation le
dit). Décochée, F: reste telle qu'elle est.

## Restaurer un autre PC (disque changé, PC qui ne démarre plus)

Se fait depuis **n'importe quel PC qui marche** et qui a FogBackup.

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

1. Sur le PC, avec FogBackup : vérifier l'accueil (tout vert), **Back up**.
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
  « … failed », date et durée) ;
- **les repères** : « This PC », Secure Boot approuvé (« trusts FOG »),
  profil de démarrage réseau ;
- **ses sauvegardes** : les cinq plus récentes avec date, type (Windows +
  boot, + data, Windows only, smaller disk) et taille, et une pastille par
  serveur FOG (vert : présente, bleu : copie en cours, barré : dans la
  corbeille). Un clic ouvre la fiche de la sauvegarde ;
- **« Restore this PC from another… »** : ouvre Restore another PC déjà réglé
  sur ce PC.

Une opération en cours indique le serveur qui la mène. Un PC est reconnu par
sa carte réseau (adresse MAC) sur tous les serveurs : s'il porte des noms
différents d'un serveur à l'autre, sa carte l'indique (« Also named … »).
L'écran se met à jour tout seul. Une sauvegarde est rattachée à un PC par son
nom, ou parce qu'une tâche de ce PC l'a utilisée. Celles qui ne vont à aucun
PC sont listées dans une carte « Not linked to a PC » : le total en haut
compte tout.

## Liste des sauvegardes, copies et corbeille

**Backups** liste les sauvegardes avec leur type (« Windows + boot »,
« Windows only », « Smaller disk ») et **une colonne par serveur FOG** des
réglages : Stored, **+ Copy here** (copie vers ce serveur), copie en cours,
Copy failed, In trash. « target » marque le serveur choisi, où vont les
nouvelles sauvegardes. Filtre en haut : **All**, **By PC**, **This PC**.

![Écran Backups : les sauvegardes et leur présence sur chaque serveur](screenshots/backups.png)

Un clic sur une sauvegarde ouvre sa **fiche** dans une fenêtre à part, posée
à côté de FogBackup : une carte par serveur, avec Restore…, Copy here et
**Move to trash…**. La fiche suit la sauvegarde choisie et se ferme quand on
change d'écran.

**Copy here** copie une sauvegarde vers un autre serveur FOG (depuis le
serveur choisi s'il l'a, sinon depuis le premier qui l'a). Le serveur qui
reçoit copie lui-même les fichiers et relit chacun pour le comparer à
l'original avant que la copie puisse être restaurée ; rien n'est jamais
écrasé, et l'original n'est jamais modifié. Compter quelques minutes par
10 Go.

**Activity** montre tout ce qui tourne sur les serveurs : sauvegardes,
restaurations et copies en cours (avec Cancel), copies échouées (Retry ou
Discard) et les dernières opérations. La pastille du menu compte les
opérations en cours.

**Supprimer une sauvegarde** : dans sa fiche, **Move to trash…** sur un
serveur. Elle va dans la **corbeille de ce serveur seulement** et y reste
30 jours ; les autres serveurs gardent leur copie. Refusé si la sauvegarde
est protégée dans FOG ou utilisée (sauvegarde, restauration ou copie en
cours). Pour la plus récente d'un PC, une deuxième confirmation est
demandée. L'écran **Trash** (bouton en haut de Backups) permet de la
remettre en place (**Put back**) ou de l'effacer tout de suite
(**Delete now…**, irréversible). Garder au moins la dernière sauvegarde
**restaurée avec succès** une fois.

Ne jamais effacer à la main un dossier du stockage des images.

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
| Le PC ne démarre pas sur le réseau (F12) | câble ? démarrage réseau UEFI activé ? choisir **IPv4**, pas IPv6 |
| « udhcpc: no lease », puis « Failed to get an IP via DHCP! » à l'écran (FOS) | le PC n'a plus de réseau : rien n'a été écrit, la tâche attend toujours. Éteindre le PC (secteur débranché 10 s), relancer. Si même le démarrage réseau n'aboutit plus, voyants allumés : redémarrer le **switch** réseau (cas déjà vu avec un petit switch de bureau qui ne relayait plus le port du PC). Si le serveur a la pause de démarrage de 10 s (voir [INSTALL.md](INSTALL.md)), « Sleeping 10 seconds… » à l'écran est normal |
| « Verification failed: Security Policy Violation » à l'écran | Secure Boot actif et FOG pas approuvé : **Trust FOG** |
| « this disk does not match the backup » à l'écran | autre disque ou Windows réinstallé : rien n'a été écrit. Recommencer avec **The disk was replaced or wiped** |
| « disk too small » à l'écran | disque plus petit : copie réduite |
| « this PC has N internal disks and nothing says which one holds Windows » | PC à plusieurs disques sauvegardé sans FogBackup 0.5.3 ou plus récent : relancer l'opération depuis FogBackup sur le PC. Rien n'a été lu ni écrit |
| « the Windows disk of this PC (fogx_disk=…) is not here » | disque de Windows absent, remplacé par un disque déjà utilisé, ou reformaté : l'effacer (il sera pris comme seul disque vierge), ou relancer FogBackup sur le PC. Rien n'a été écrit |
| « several disks carry the id… » | deux disques clonés portent le même identifiant : débrancher le clone le temps de l'opération |
| Écran noir après le téléchargement (ASUS X201EP…) | firmware qui refuse l'iPXE récent : voir « Special PCs » dans [INSTALL.md](INSTALL.md#11-special-pcs-and-firmware-pitfalls) |
| Après une restauration sur disque neuf, le PC ne trouve pas Windows | rare : fogx recrée l'entrée de démarrage ; sinon F12 → Windows Boot Manager, ou un outil de dépannage sur clé USB capable de démarrer un Windows installé |
| Une restauration préparée ne doit plus avoir lieu | **Cancel the prepared restore** (Restore another PC), ou **Cancel it** sur l'accueil du PC |
| FogBackup refuse la clé | clé recopiée incomplètement, ou désactivée dans FOG : en émettre une nouvelle, voir [INSTALL.md §9.1](INSTALL.md#91-fog-account-for-fogbackup) |

## Ce qu'il ne faut pas faire

- Cocher « The disk was replaced or wiped » pour un PC dont on veut garder
  D: : tout le disque est effacé.
- Remettre les clés Secure Boot d'usine dans le BIOS.
- Activer les options PXE du serveur DHCP du réseau (box, NAS, routeur), ou
  ajouter un second serveur DHCP : c'est le proxy DHCP du serveur FOG qui sert
  le démarrage réseau.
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
