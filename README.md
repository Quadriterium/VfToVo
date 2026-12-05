# VF to VO

Application Windows WPF en C# / .NET 10, utilisant FFmpeg et FFprobe (livres avec l'application, non versionnes dans git).

## Installation

Prerequis : Windows 10/11, [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) et PowerShell 7.

```powershell
git clone <url-du-depot> VfToVo
cd VfToVo
.\Get-FFmpeg.ps1      # telecharge FFmpeg 8.0 dans .\ffmpeg\ (non versionne)
.\vftovo.ps1          # compile dans .\app\ au premier lancement, puis ouvre la fenetre
```

### Ou placer FFmpeg

FFmpeg (environ 200 Mo) n'est pas pousse sur git : le dossier `ffmpeg\` est ignore par `.gitignore`.
La compilation attend exactement :

```
VfToVo\
  ffmpeg\
    ffmpeg.exe
    ffprobe.exe
    LICENSE.txt   (facultatif, copie si present)
    README.txt    (facultatif, copie si present)
  VfToVo.csproj
```

`Get-FFmpeg.ps1` les recupere depuis le build « essentials » de gyan.dev (version testee : 8.0, licence GPL v3 ;
`-Version` pour une autre version, `-Force` pour remplacer). On peut aussi y copier a la main les fichiers
`bin\ffmpeg.exe` et `bin\ffprobe.exe` de n'importe quel build Windows de FFmpeg.
Sans ces fichiers, la compilation s'arrete avec un message explicite.
A la compilation ils sont copies dans `ffmpeg\` a cote de `VfToVo.exe` : aucune installation ni PATH n'est necessaire.

### Commande `vftovo` dans PowerShell

Pour appeler `vftovo` depuis n'importe quel dossier, sans ecrire de chemin a la main :

1. Une seule fois, depuis le dossier du clone, enregistrer son emplacement dans la variable
   d'environnement utilisateur `VFTOVO_HOME` (a refaire seulement si le clone est deplace) :

   ```powershell
   [Environment]::SetEnvironmentVariable('VFTOVO_HOME', $PWD.Path, 'User')
   $env:VFTOVO_HOME = $PWD.Path
   ```

2. Ajouter a son profil (`notepad $PROFILE`) :

   ```powershell
   if ($env:VFTOVO_HOME) { Set-Alias vftovo (Join-Path $env:VFTOVO_HOME 'vftovo.ps1') }
   ```

puis recharger le profil :

```powershell
. $PROFILE
vftovo
```

## Utilisation

- Sans arguments, le film le plus recent directement dans Telechargements est preselectionne, selon sa date de modification. Les fichiers non-video et les telechargements incomplets sont ignores ; sans film disponible, la fenetre affiche une zone de depot.
- Un film passe explicitement en argument est prioritaire. Le bouton Parcourir/Changer (Ctrl+O) et le glisser-deposer permettent de choisir un autre film.
- Modifier le nom dans Fichier cree (l'extension .mkv est ajoutee si besoin), ou choisir le dossier avec Enregistrer sous.
  Un nom invalide, identique a la source ou deja existant est signale sous le champ et bloque Convertir.
- Choisir les pistes audio et sous-titres par defaut (langue, format, canaux et titre affiches en clair), puis Convertir (Entree).
- L'anglais et les sous-titres francais complets sont preselectionnes lorsqu'ils sont identifies dans le fichier.
- Sans piste anglaise, la piste audio actuelle par defaut est retenue (sinon la premiere). Sans sous-titres francais, aucun sous-titre n'est active par defaut. Un avertissement apparait sous la liste concernee.
- Les pistes avec une langue inconnue restent selectionnables manuellement.
- Pendant la conversion : progression, temps restant estime et progression dans la barre des taches ; Annuler (Echap).
- L'interface suit le theme clair/sombre de Windows (theme Fluent de WPF).

```powershell
vftovo 'D:\Films\film.mkv'                  # Fenetre avec ce film
vftovo 'D:\Films\film.mkv' 'D:\Films\film.VO.mkv'  # Conversion directe
```

Il ne s'agit pas d'une traduction : les pistes anglaises/francaises doivent deja exister.
La sortie de l'interface est un MKV : la video est copiee sans reencodage,
les autres pistes audio et sous-titres, les pieces jointes, les metadonnees et les chapitres sont conserves.
L'audio est copie tel quel, sauf le DTS (illisible sur beaucoup de televiseurs, dont les Samsung recents) :
chaque piste DTS est convertie en AC3 (640 kbit/s, 192 kbit/s en stereo), ramenee en 5.1 si elle a plus de canaux,
et « DTS » est remplace par « AC3 » dans son titre.
L'audio choisi passe en premiere position. Seules les pistes choisies sont marquees par defaut.
Les autres dispositions (par exemple sous-titres forces) sont conservees.
Le lecteur video peut toutefois appliquer ses propres preferences de langue.

La source n'est jamais modifiee. Une sortie existante est refusee.
Le fichier est d'abord ecrit temporairement dans le dossier de sortie puis renomme a la fin.
Annuler ou fermer pendant la conversion arrete FFmpeg et supprime le fichier temporaire.

## Code

- `MainWindow.cs` : construction de la fenetre (theme Fluent), etats de l'interface et libelles des pistes.
- `MediaConverter.cs` : analyse JSON FFprobe, choix des langues, arguments FFmpeg et suivi du processus.
- `App.cs` : demarrage de l'interface ou conversion directe avec deux arguments.
- `VfToVo.ico` : icone de l'executable et de la fenetre.
- `Verify.ps1` : tests avec des films synthetiques, sans toucher aux films personnels.
- `vftovo.ps1` : lanceur (fenetre ou conversion directe), compile l'application si besoin.
- `Get-FFmpeg.ps1` : telechargement de FFmpeg dans `ffmpeg\`.

## Compilation

```powershell
dotnet publish .\VfToVo.csproj -c Release -o .\app
.\app\VfToVo.exe
```

`vftovo.ps1` lance l'executable publie et le compile s'il manque.
Apres modification du code C#, republier avec la commande ci-dessus (fermer l'application auparavant).
L'application necessite le runtime .NET Desktop 10.

Pour mettre FFmpeg a jour : `.\Get-FFmpeg.ps1 -Version <version> -Force`, puis republier.
Pour utiliser ponctuellement une autre installation :

```powershell
$env:VFTOVO_FFMPEG = 'C:\outils\ffmpeg\bin\ffmpeg.exe'
$env:VFTOVO_FFPROBE = 'C:\outils\ffmpeg\bin\ffprobe.exe'
```

## Tests

Depuis PowerShell 7.6 (.NET 10) :

```powershell
.\Verify.ps1
```

Les executables FFmpeg/FFprobe peuvent etre passes avec `-FFmpeg` et `-FFprobe`.