using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace Bs1.AP.Client;

public readonly record struct Phrase(string French, object[] Args)
{
    public string Show()
    {
        var format = Lang.T(French);
        return Args == null || Args.Length == 0 ? format : string.Format(format, Args);
    }

    public static Phrase Of(string french, params object[] args) => new(french, args);
}

public readonly record struct Tr(string French)
{
    public override string ToString() => Lang.T(French);
}

public sealed class Words
{
    readonly string[] _parts;
    public Words(IEnumerable<string> parts) => _parts = parts.ToArray();
    public override string ToString() => string.Join(", ", _parts.Select(Lang.T));
}

static class Lang
{
    static string _code = "fr";
    static readonly HashSet<DependencyObject> SkipSet = [];
    static readonly ConditionalWeakTable<object, Original> Texts = new();
    static readonly ConditionalWeakTable<object, Original> Contents = new();
    static readonly ConditionalWeakTable<object, Original> Headers = new();
    static readonly ConditionalWeakTable<object, Original> Tips = new();

    public static event Action? Changed;

    public static bool English => _code == "en";

    public static string Code => _code;

    public static void Use(string code)
    {
        var lang = code == "en" ? "en" : "fr";
        if (_code == lang)
            return;
        _code = lang;
        Changed?.Invoke();
    }

    public static void Skip(DependencyObject obj) => SkipSet.Add(obj);

    public static string T(string fr)
    {
        if (fr.Length == 0 || !English)
            return fr;
        return En.TryGetValue(fr, out var en) ? en : fr;
    }

    public static string TF(string fr, params object[] args) => string.Format(T(fr), args);

    public static void Apply(DependencyObject root)
    {
        if (SkipSet.Contains(root))
        {
            Walk(root);
            return;
        }

        if (root is TextBlock block && !string.IsNullOrEmpty(block.Text))
        {
            var shown = Translate(Texts, block, block.Text);
            if (shown != block.Text)
                block.Text = shown;
        }

        if (root is ContentControl control and not Window)
        {
            if (control.Content is string content && content.Length > 0)
            {
                var shown = Translate(Contents, control, content);
                if (shown != content)
                    control.Content = shown;
            }
        }

        if (root is FrameworkElement element && element.ToolTip is string tip && tip.Length > 0)
        {
            var shown = Translate(Tips, element, tip);
            if (shown != tip)
                element.ToolTip = shown;
        }

        if (root is ListView list && list.View is GridView grid)
        {
            foreach (var column in grid.Columns)
            {
                if (column.Header is not string header || header.Length == 0)
                    continue;
                var shown = Translate(Headers, column, header);
                if (shown != header)
                    column.Header = shown;
            }
        }

        Walk(root);
    }

    static void Walk(DependencyObject root)
    {
        var children = new List<DependencyObject>();
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep)
                children.Add(dep);
        }
        foreach (var child in children)
            Apply(child);
    }

    static string Translate(ConditionalWeakTable<object, Original> table, object key, string current)
    {
        if (!table.TryGetValue(key, out var stored))
        {
            stored = new Original { Text = current };
            table.Add(key, stored);
        }
        else if (current != stored.Applied)
        {
            stored.Text = current;
        }
        stored.Applied = T(stored.Text);
        return stored.Applied;
    }

    sealed class Original
    {
        public string Text = "";
        public string Applied = "";
    }

    static readonly Dictionary<string, string> En = new()
    {
        ["Client hors jeu"] = "Out-of-game client",
        ["La room est ici. Le jeu reste à côté."] = "The room is here. The game stays beside it.",
        ["Lancer BioShock Remastered"] = "Launch BioShock Remastered",
        ["BioShock Remastered est déjà lancé."] = "BioShock Remastered is already running.",
        ["Lancement de BioShock Remastered…"] = "Launching BioShock Remastered…",
        ["déjà lancé"] = "already running",
        ["lancement…"] = "launching…",
        ["Lancement"] = "Launch",
        ["Générer un rapport de bug"] = "Create a bug report",
        ["Fais un ticket sur le Discord et envoie le zip du rapport de bug."] = "Open a ticket on Discord and send the bug report zip.",
        ["1. Crée le rapport ci-dessus.  2. Ouvre le Discord et fais un ticket.  3. Glisse le zip dans le ticket."] = "1. Create the report above.  2. Open Discord and make a ticket.  3. Drop the zip into the ticket.",
        ["Ouvrir le ticket Discord"] = "Open the Discord ticket",
        ["Rapport {0} créé. Fais un ticket sur le Discord et glisses-y le zip."] = "Report {0} created. Open a ticket on Discord and drop the zip into it.",
        ["Envoyer automatiquement au développeur"] = "Send automatically to the developer",
        ["Envoie sur le Discord du développeur : ton texte, les fichiers joints, les journaux, l'adresse de la room et ton nom de slot. Pas de mot de passe."] = "Sends to the developer's Discord: your text, attached files, logs, room address and slot name. No password.",
        ["envoyé"] = "sent",
        ["Envoyer"] = "Send",
        ["Envoi du rapport {0}…"] = "Sending report {0}…",
        ["Rapport {0} envoyé au développeur. Merci !"] = "Report {0} sent to the developer. Thank you!",
        ["Envoi impossible ({0}). Le rapport est gardé : réessaie avec « Envoyer »."] = "Could not send ({0}). The report is kept: retry with \"Send\".",
        ["envoi non configuré"] = "sending not configured",
        ["rapport trop gros"] = "report too large",
        ["délai dépassé"] = "timed out",
        ["pas de connexion"] = "no connection",
        ["Signaler un bug"] = "Report a bug",
        ["Décris le problème : le client joint le diagnostic et les journaux dans un zip à envoyer au développeur. Le mot de passe de la room n'est pas inclus."] = "Describe the problem: the client adds diagnostics and logs to a zip you send to the developer. The room password is not included.",
        ["Astuce : crée le rapport juste après le bug, avec le jeu encore ouvert."] = "Tip: create the report right after the bug, with the game still running.",
        ["Titre (obligatoire)"] = "Title (required)",
        ["Type"] = "Type",
        ["Objet non reçu"] = "Item not received",
        ["Check non envoyé"] = "Check not sent",
        ["Crash ou freeze du jeu"] = "Game crash or freeze",
        ["Connexion à la room"] = "Room connection",
        ["Problème du client"] = "Client problem",
        ["Génération / YAML"] = "Generation / YAML",
        ["Autre"] = "Other",
        ["Fréquence"] = "Frequency",
        ["Une fois"] = "Once",
        ["Parfois"] = "Sometimes",
        ["À chaque fois"] = "Every time",
        ["Je ne sais pas"] = "I don't know",
        ["Que s'est-il passé ? (obligatoire)"] = "What happened? (required)",
        ["Comment le reproduire ? (facultatif)"] = "How to reproduce it? (optional)",
        ["Captures d'écran ou autres fichiers (facultatif)"] = "Screenshots or other files (optional)",
        ["Ajouter des fichiers"] = "Add files",
        ["Retirer les fichiers"] = "Remove files",
        ["Créer le rapport"] = "Create report",
        ["MES RAPPORTS"] = "MY REPORTS",
        ["Aucun rapport pour l'instant."] = "No report yet.",
        ["Montrer le zip"] = "Show zip",
        ["Copier le résumé"] = "Copy summary",
        ["Résumé copié."] = "Summary copied.",
        ["Supprimer"] = "Delete",
        ["Supprimer définitivement le rapport « {0} » ?"] = "Permanently delete the report \"{0}\"?",
        ["Impossible : {0}"] = "Failed: {0}",
        ["Ignoré (plus de 20 Mo) : {0}"] = "Skipped (over 20 MB): {0}",
        ["Aucun fichier joint."] = "No file attached.",
        ["Remplis le titre et la description."] = "Fill in the title and description.",
        ["Création du rapport…"] = "Creating the report…",
        ["Rapport {0} créé. Envoie le zip au développeur (le résumé est dans « Copier le résumé »)."] = "Report {0} created. Send the zip to the developer (use \"Copy summary\" for the text).",
        ["Crée un zip sur le bureau : diagnostic du mod BioShock Remastered et journaux. Sans mot de passe."] = "Creates a zip on the desktop: BioShock Remastered mod diagnostics and logs. No password.",
        ["Crée une archive sur le bureau (journaux, session, sans mot de passe)."] = "Creates an archive on the desktop (logs, session, no password).",
        ["Changer la langue (Français / English)."] = "Change the language (Français / English).",
        ["Ferme le client texte d'Archipelago avant de rejoindre. Un slot, un client."] = "Close Archipelago's text client before joining. One slot, one client.",
        ["Adresse"] = "Address",
        ["Mot de passe"] = "Password",
        ["Rejoindre"] = "Join",
        ["Quitter"] = "Leave",
        ["Hors ligne"] = "Offline",
        ["Rapture est derrière toi. L'objectif est enregistré."] = "Rapture is behind you. The goal is registered.",
        ["Les objets reçus s'affichent ici. Le mod les injecte en jeu."] = "Received items show up here. The mod injects them in-game.",
        ["Aucune room"] = "No room",
        ["Objets reçus"] = "Received items",
        ["Objet"] = "Item",
        ["Trouvé"] = "Found",
        ["Filtrer un emplacement"] = "Filter a location",
        ["Seulement les checks ouverts"] = "Open checks only",
        ["Afficher le radar in-game"] = "Show in-game markers",
        ["Radar in-game"] = "In-game markers",
        ["Marqueurs in-game"] = "In-game markers",
        ["File items jeu pleine ({0}/{1}) — attente."] = "Game item queue full ({0}/{1}) — waiting.",
        ["Reçu {0} · file {1}"] = "Received {0} · queue {1}",
        ["Reçu {0} → {1} · file {2}"] = "Received {0} → {1} · queue {2}",
        ["File checks : {0} en attente"] = "Check queue: {0} waiting",
        ["File d'attente : checks {0} · items {1} (max {2})"] = "Queue: checks {0} · items {1} (max {2})",
        ["Le mod n'est pas encore dans le jeu. Le client l'installera au prochain lancement, ou via État de la configuration."] = "The mod is not in the game yet. The client will install it on next launch, or via Setup.",
        ["Checks ouverts seulement"] = "Open checks only",
        ["Niveau"] = "Level",
        ["Remplacer le loot au sol"] = "Replace ground loot",
        ["Corps d'ennemis"] = "Enemy corpses",
        ["Fouiller le corps d'un ennemi tué compte comme un check (nombre par niveau), avec l'icône et le nom Archipelago."] = "Searching a killed enemy's body counts as a check (number per level), with the Archipelago icon and name.",
        ["NOUVEAU — À TESTER (PLAYTEST)"] = "NEW — TO TEST (PLAYTEST)",
        ["Sauver ou récolter une Little Sister compte comme un check (21 au total)."] = "Saving or harvesting a Little Sister counts as a check (21 in total).",
        ["On : un objet vanilla ramassé au sol (munitions, soins, nourriture, armes) ne donne que 1 dollar. Conteneurs, coffres et distributeurs gardent leur contenu."] = "On: a vanilla item picked up from the ground (ammo, health, food, weapons) only gives 1 dollar. Containers, safes and vending machines keep their contents.",
        ["La room est ouverte dans Partie. Lance BioShock Remastered : les checks partent quand tu ramasses ou fouilles en jeu."] = "The room is open on Game. Launch BioShock Remastered: checks are sent when you pick up or search in-game.",
        ["Emplacement"] = "Location",
        ["État"] = "State",
        ["Tous les niveaux"] = "All levels",
        ["fait"] = "done",
        ["ouvert"] = "open",
        ["Jeu introuvable. Définis BS1_PATH."] = "Game not found. Set BS1_PATH.",
        ["Jeu trouvé."] = "Game found.",
        ["Indique le nom du slot."] = "Enter the slot name.",
        ["Connexion…"] = "Connecting…",
        ["Souris · {0} check"] = "Mouse · {0} check",
        ["Souris · {0} checks"] = "Mouse · {0} checks",
        ["Check"] = "Check",
        ["Pickup"] = "Pickup",
        ["Item"] = "Item",
        ["{0} checks."] = "{0} checks.",
        ["{0} pickups."] = "{0} pickups.",
        ["Rapport créé sur le bureau : {0}"] = "Bug report created on the desktop: {0}",
        ["Impossible de créer le rapport : {0}"] = "Could not create the report: {0}",
        ["Le client BioShock Remastered est déjà ouvert."] = "The BioShock Remastered client is already open.",
        ["Adresse invalide : {0}"] = "Invalid address: {0}",
        ["Impossible de joindre la room : {0}"] = "Could not reach the room: {0}",
        ["Impossible de joindre la room : adresse invalide"] = "Could not reach the room: invalid address",
        ["adresse invalide"] = "invalid address",
        ["La room ne répond pas."] = "The room is not responding.",
        ["Déconnecté"] = "Disconnected",
        ["Pas connecté à la room."] = "Not connected to the room.",
        ["objet {0}"] = "item {0}",
        ["départ"] = "start",
        ["toi"] = "you",
        ["par {0}"] = "by {0}",
        ["Serveur"] = "Server",
        ["Joueur {0}"] = "Player {0}",
        ["Connexion interrompue : {0}"] = "Connection lost: {0}",
        ["Connexion perdue"] = "Connection lost",
        ["paquet refusé"] = "packet rejected",
        ["Ce slot joue à « {0} », pas à {1}."] = "This slot plays « {0} », not {1}.",
        ["Connecté · {0}"] = "Connected · {0}",
        ["room"] = "room",
        ["Objectif non enregistré : {0}"] = "Goal not registered: {0}",
        ["Reçu {0}"] = "Received {0}",
        ["LocationScouts : {0} emplacement(s)"] = "LocationScouts: {0} location(s)",
        ["LocationScouts échoué : {0}"] = "LocationScouts failed: {0}",
        ["Scouts reçus : {0}"] = "Scouts received: {0}",
        ["Scout manquant {0} : vanilla laissé"] = "Missing scout {0}: vanilla left",
        ["Scout à toi {0} : {1} → vanilla bloqué"] = "Scout yours {0}: {1} → vanilla blocked",
        ["Scout foreign {0} : {1} pour {2} → vanilla retiré"] = "Scout foreign {0}: {1} for {2} → vanilla removed",
        ["Pickup bloqué : {0}"] = "Pickup blocked: {0}",
        ["Pickup monde retiré : {0}"] = "World pickup removed: {0}",
        ["Check claim : {0}"] = "Check claim: {0}",
        ["Vanilla en file pour retrait : {0}"] = "Vanilla queued for remove: {0}",
        ["Vanilla retiré inventaire : {0}"] = "Vanilla removed from inventory: {0}",
        ["Vanilla non retiré ({0}) : {1}"] = "Vanilla not removed ({0}): {1}",
        ["Vanilla remove échoué : {0}"] = "Vanilla remove failed: {0}",
        ["Vanilla non retirable (inventaire) : {0}"] = "Vanilla not removable (inventory): {0}",
        ["Scout manquant {0} : strip vanilla quand même"] = "Missing scout {0}: strip vanilla anyway",
        ["Scout à toi {0} : {1}"] = "Scout yours {0}: {1}",
        ["Scout foreign {0} : {1} pour {2}"] = "Scout foreign {0}: {1} for {2}",
        ["pour toi"] = "for you",
        ["pour {0}"] = "for {0}",
        ["aucun slot à ce nom"] = "no slot with that name",
        ["ce slot n'est pas BioShock Remastered"] = "this slot is not BioShock Remastered",
        ["mot de passe incorrect"] = "wrong password",
        ["version d'Archipelago incompatible"] = "incompatible Archipelago version",
        ["raison inconnue"] = "unknown reason",
        ["La room a refusé la connexion : {0}."] = "The room refused the connection: {0}.",
        ["Jeu non lancé"] = "Game not running",
        ["Jeu : {0}"] = "Game: {0}",
        ["réponse vide"] = "empty reply",
        ["DLL ancienne. Relance le jeu pour la charger."] = "Old DLL. Restart the game to load it.",
        ["Jeu en scan ({0})"] = "Game scanning ({0})",
        ["attente"] = "waiting",
        ["menu"] = "menu",
        ["Jeu : {0}, {1} pickups"] = "Game: {0}, {1} pickups",
        ["fermé"] = "closed",
        ["Réglages"] = "Options",
        ["Retour à la partie"] = "Back to the game",
        ["Réglages Archipelago"] = "Archipelago options",
        ["Ces réglages deviennent le YAML de ton slot. L'hôte en a besoin avant de générer la partie. Le jeu, lui, ne reçoit toujours pas les objets dans l'inventaire."] = "These options become your slot YAML. The host needs it before generating. Received items still do not enter the game inventory.",
        ["À QUOI TU JOUES"] = "WHAT YOU PLAY",
        ["Nom de slot"] = "Slot name",
        ["16 caractères maximum. Tu rejoins avec ce nom exact."] = "16 characters maximum. You join with this exact name.",
        ["CAMPAGNE"] = "CAMPAIGN",
        ["BioShock Remastered"] = "BioShock Remastered",
        ["Niveaux : Lighthouse → Welcome to Rapture → Medical Pavilion → Neptune's Bounty → Smuggler's Hideout → Arcadia → Farmer's Market → Fort Frolic → Hephaestus → Ryan's Quarters → Olympus Heights → Apollo Square → Point Prometheus → Proving Grounds → Fontaine. Objectif : vaincre Fontaine."] = "Levels: Lighthouse → Welcome to Rapture → Medical Pavilion → Neptune's Bounty → Smuggler's Hideout → Arcadia → Farmer's Market → Fort Frolic → Hephaestus → Ryan's Quarters → Olympus Heights → Apollo Square → Point Prometheus → Proving Grounds → Fontaine. Goal: defeat Fontaine.",
        ["Catalogue : {0} emplacements (filtrés par location_scope à la génération)."] = "Catalog: {0} locations (filtered by location_scope at generation).",
        ["OPTIONS"] = "OPTIONS",
        ["Périmètre des checks"] = "Location scope",
        ["Clés"] = "Key",
        ["Clés + ressources"] = "Key + resources",
        ["+ coffres / vendeurs"] = "+ safes / vendors",
        ["+ conteneurs"] = "+ containers",
        ["Tout"] = "Everything",
        ["Clés = armes / plasmides / outils. Ressources = ADAM, trousses, EVE. Tout = consommables et Gene Banks inclus."] = "Key = weapons / plasmids / tools. Resources = ADAM, kits, EVE. Everything = consumables and Gene Banks included.",
        ["Kit de départ"] = "Starting kit",
        ["Aucun"] = "None",
        ["Basique"] = "Basic",
        ["Complet"] = "Full",
        ["Basique = Wrench. Complet = + Incineration, Telekinesis, Research Camera (évite les softlocks d'histoire)."] = "Basic = Wrench. Full = + Incineration, Telekinesis, Research Camera (avoids story softlocks).",
        ["Normal"] = "Normal",
        ["Équilibrage de la progression"] = "Progression balancing",
        ["Désactivé"] = "Disabled",
        ["Extrême"] = "Extreme",
        ["Plus c'est haut, plus Archipelago avance la progression pour éviter un début bloqué."] = "Higher moves progression earlier, so the start is less likely to stall.",
        ["Accessibilité"] = "Accessibility",
        ["Complète"] = "Full",
        ["Minimale"] = "Minimal",
        ["Complète : tout est accessible. Minimale : seule la victoire sur Fontaine est garantie."] = "Full: everything can be reached. Minimal: only defeating Fontaine is guaranteed.",
        ["Accès aux niveaux mélangé"] = "Shuffle level access",
        ["Off — histoire"] = "Off — story",
        ["On — items Access"] = "On — Access items",
        ["Little Sisters"] = "Little Sisters",
        ["Off"] = "Off",
        ["On — checks"] = "On — checks",
        ["Strip loot vanilla"] = "Strip vanilla loot",
        ["On"] = "On",
        ["Pièges (%)"] = "Traps (%)",
        ["Clés de niveau"] = "Level keys",
        ["Forcer le check sélectionné"] = "Force the selected check",
        ["Redonner mes objets reçus"] = "Give my received items again",
        ["indice"] = "hint",
        ["Clé de niveau"] = "Level key",
        ["Accès fermé : il te manque la clé de {0}."] = "Closed: you are missing the key for {0}.",
        ["Accès refusé : il te manque la clé de {0}. Retour en arrière."] = "Access denied: you are missing the key for {0}. Going back.",
        ["Attention : tu n'as pas la clé de {0}. Ne change pas de niveau."] = "Warning: you do not have the key for {0}. Do not change level.",
        ["INDICE"] = "HINT",
        ["Indice : un objet demandé est chez toi - {0}"] = "Hint: a requested item is in your world - {0}",
        ["Redonner après une mort ou un chargement"] = "Give again after a death or a load",
        ["J'ai fini le jeu : envoyer l'objectif"] = "I finished the game: send the goal",
        ["Envoyer l'objectif au serveur ? Fais-le seulement si tu as battu Fontaine."] = "Send the goal to the server? Only do this if you beat Fontaine.",
        ["Connecte-toi au serveur avant d'envoyer l'objectif."] = "Connect to the server before sending the goal.",
        ["Envoyer les checks oubli\u00e9s en changeant de niveau"] = "Send forgotten checks when changing level",
        ["{0} check(s) oubli\u00e9(s) dans {1} : envoi automatique."] = "{0} forgotten check(s) in {1}: sent automatically.",
        ["Sauvegarde auto après un check"] = "Autosave after a check",
        ["Tous les objets reçus sont redonnés, sauf les pièges (tu peux les avoir en double). Continuer ?"] = "Every received item is given again, except traps (you may get duplicates). Continue?",
        ["Forcer les checks autour de toi"] = "Force the checks around you",
        ["Aucun check ouvert autour de toi. Vérifie que le jeu est lancé et la room connectée."] = "No open check around you. Make sure the game is running and the room is connected.",
        ["Envoyer ces {0} check(s) sans les ramasser ? C'est définitif."] = "Send these {0} check(s) without picking them up? This cannot be undone.",
        ["Choisis d'abord un check ouvert dans la liste."] = "First pick an open check in the list.",
        ["Envoyer le check « {0} » sans le ramasser en jeu ? C'est définitif."] = "Send check \"{0}\" without picking it up in game? This cannot be undone.",
        ["Impossible : connecte-toi à la room, ou ce check ne fait pas partie de ta seed."] = "Not possible: connect to the room, or this check is not part of your seed.",
        ["Mes clés chez les autres"] = "My keys in other worlds",
        ["Multimonde seulement, avec les clés de niveau sur On : tes clés sont placées chez les autres joueurs. Sans effet en solo."] = "Multiworld only, with level keys On: your keys are placed in other players' worlds. No effect in solo.",
        ["Expérimental. On : chaque niveau demande une clé mélangée dans le multimonde. Sans elle, tu es renvoyé au niveau précédent."] = "Experimental. On: each level needs a key shuffled into the multiworld. Without it, you are sent back to the previous level.",
        ["Niveau {0} verrouillé : retour vers {1}."] = "Level {0} locked: sending you back to {1}.",
        ["Niveau {0} verrouillé : retour vers {1} impossible, mets le mod à jour."] = "Level {0} locked: could not send you back to {1}, update the mod.",
        ["Conteneurs en check (%)"] = "Containers as checks (%)",
        ["Part des conteneurs tirés au sort comme checks à chaque seed. N'agit qu'avec la portée conteneurs ou tout."] = "Share of containers randomly picked as checks for each seed. Only applies with the containers or everything scope.",
        ["Pourcentage de filler remplacé par Health Drain / EVE Drain."] = "Percentage of filler replaced by Health Drain / EVE Drain.",
        ["{0} checks"] = "{0} checks",
        ["Drops ennemis"] = "Enemy drops",
        ["Coupé. Le butin d'un ennemi reste celui du jeu, par exemple la table MeleeThugPipe sur sa clé. Ce n'est pas un check."] = "Off. An enemy's loot stays the game's own drop, for example the MeleeThugPipe table on its wrench. It is not a check.",
        ["Pas branché. Le jeu ne meurt pas quand un autre joueur meurt, et l'inverse non plus."] = "Not wired. The game does not die when another player dies, and the reverse is also not wired.",
        ["Enregistrer le YAML"] = "Save the YAML",
        ["Copier"] = "Copy",
        ["Enregistrer sous…"] = "Save as…",
        ["Afficher le fichier"] = "Show the file",
        ["YAML enregistré : {0}"] = "YAML saved: {0}",
        ["YAML copié dans le presse-papiers."] = "YAML copied to the clipboard.",
        ["Enregistre d'abord le YAML."] = "Save the YAML first.",
        ["Indique un nom de slot (1 à 16 caractères)."] = "Enter a slot name (1 to 16 characters).",
        ["BIOSHOCK REMASTERED • ARCHIPELAGO"] = "BIOSHOCK REMASTERED • ARCHIPELAGO",
        ["Bienvenue à Rapture."] = "Welcome to Rapture.",
        ["Rejoins une room, ou héberge la tienne. Les checks et les objets reçus sont dans Partie — le mod les donne en jeu."] = "Join a room, or host your own. Checks and received items are on the Game page — the mod grants them in-game.",
        ["Rejoindre un multimonde"] = "Join a multiworld",
        ["Rejoindre la partie"] = "Join the game",
        ["J'ai fini avec ce multimonde"] = "I'm done with this multiworld",
        ["Ton multimonde {0} est prêt !"] = "Your multiworld {0} is ready!",
        [" (seed {0})"] = " (seed {0})",
        [" Progression : {0} / {1} checks."] = " Progress: {0} / {1} checks.",
        ["Connecté à {0}{1}.{2} Lance BioShock, puis « Rejoindre la partie » pour rouvrir la room. « J'ai fini avec ce multimonde » oublie la seed."] = "Connected to {0}{1}.{2} Launch BioShock Remastered, then \"Join the game\" to reopen the room. \"I'm done with this multiworld\" forgets the seed.",
        ["Terminer ce multimonde ? Les sauvegardes faites pendant cette seed seront retirées du jeu (rangées dans le dossier bs1ap\archive). Le mod reste installé."] = "Finish this multiworld? Saves made during this seed will be removed from the game (kept in the bs1ap\archive folder). The mod stays installed.",
        ["Ferme BioShock avant de terminer ce multimonde."] = "Close BioShock before finishing this multiworld.",
        ["{0} fichier(s) de la seed retiré(s) du jeu, rangé(s) dans {1}"] = "{0} seed file(s) removed from the game, stored in {1}",
        ["Session oubliée, mais {0} fichier(s) n'ont pas pu être retirés."] = "Session forgotten, but {0} file(s) could not be removed.",
        ["Session oubliée. Tu peux rejoindre une nouvelle seed."] = "Session forgotten. You can join a new seed.",
        ["Héberger un multimonde"] = "Host a multiworld",
        ["MENU"] = "MENU",
        ["Accueil"] = "Home",
        ["Partie"] = "Game",
        ["État de la configuration"] = "Setup status",
        ["Le client ne remplace pas les scripts du jeu. Il lit la partie à côté, par la DLL déjà placée dans le dossier du jeu."] = "The client does not replace the game scripts. It reads the game beside it, through the DLL already placed in the game folder.",
        ["DLL dans le jeu"] = "In-game DLL",
        ["Ouvrir le dossier du jeu"] = "Open the game folder",
        ["DLL absente : le jeu n'est pas trouvé."] = "DLL missing: the game was not found.",
        ["Présente : {0}"] = "Present: {0}",
        ["dinput8.dll absente à côté de BioshockHD.exe. Relance le jeu après l'avoir copiée."] = "dinput8.dll is missing next to BioshockHD.exe. Restart the game after copying it.",
        ["dinput8.dll absente à côté du client."] = "dinput8.dll is missing next to the client.",
        ["Pas encore installé."] = "Not installed yet.",
        ["Installé et à jour : {0}"] = "Installed and up to date: {0}",
        ["Installé, mais différent de la version du client : mets-le à jour."] = "Installed, but different from the client version: update it.",
        ["Installer"] = "Install",
        ["Mettre à jour"] = "Update",
        ["Mettre à jour le mod"] = "Update the mod",
        ["Réinstaller le mod"] = "Reinstall the mod",
        ["Retirer"] = "Remove",
        ["Mod installé dans le dossier du jeu."] = "Mod installed in the game folder.",
        ["Mod installé. Relance BioShock Remastered pour charger la nouvelle DLL."] = "Mod installed. Relaunch BioShock Remastered to load the new DLL.",
        ["Mod déjà retiré."] = "Mod already removed.",
        ["Mod retiré du dossier du jeu."] = "Mod removed from the game folder.",
        ["Mod retiré. Relance BioShock Remastered (ou vérifie les fichiers Steam) pour finir."] = "Mod removed. Relaunch BioShock Remastered (or verify Steam files) to finish.",
        ["Mod entièrement retiré du jeu."] = "Mod fully removed from the game.",
        ["Le client va redémarrer pour terminer la mise à jour."] = "The client will restart to finish the update.",
        ["Mod retiré du jeu. Ferme ce client pour finir de supprimer Mods\\Bs1AP."] = "Mod removed from the game. Close this client to finish deleting Mods\\Bs1AP.",
        ["Installation impossible : {0}"] = "Install failed: {0}",
        ["Retrait impossible : {0}"] = "Remove failed: {0}",
        ["Le client implémente le mod dans BioShock : dinput8.dll à côté de BioshockHD.exe + pack Mods\\Bs1AP (comme un vrai mod). Au lancement du jeu, la DLL peut ouvrir ce client."] = "The client installs the mod into BioShock: dinput8.dll next to BioshockHD.exe + Mods\\Bs1AP pack (like a real mod). When the game starts, the DLL can open this client.",
        ["Mod in-jeu (dinput8 + Mods\\Bs1AP)"] = "In-game mod (dinput8 + Mods\\Bs1AP)",
        ["Pack Mods\\Bs1AP"] = "Mods\\Bs1AP pack",
        ["Pack Mods\\Bs1AP : jeu introuvable."] = "Mods\\Bs1AP pack: game not found.",
        ["Pack Mods\\Bs1AP absent — Installer le crée."] = "Mods\\Bs1AP pack missing — Install creates it.",
        ["Pack Mods\\Bs1AP absent — Mettre à jour le mod le crée."] = "Mods\\Bs1AP pack missing — Update the mod creates it.",
        ["Présent : {0}"] = "Present: {0}",
        ["Dossier présent mais client manquant : {0}"] = "Folder present but client missing: {0}",
        ["Pas encore installé. Clique Installer : le client le met dans le jeu."] = "Not installed yet. Click Install: the client puts it into the game.",
        ["Pas encore installé. Clique « Mettre à jour le mod » pour l'écrire dans le jeu."] = "Not installed yet. Click \"Update the mod\" to write it into the game.",
        ["Installé, mais différent de la version du client : clique « Mettre à jour le mod »."] = "Installed, but different from the client version: click \"Update the mod\".",
        ["Patch client dispo : {0}. Clique « Mettre à jour le mod » pour l'appliquer."] = "Client patch available: {0}. Click \"Update the mod\" to apply it.",
        ["Rien n'est écrit dans le jeu tant que tu ne cliques pas Mettre à jour / Installer."] = "Nothing is written into the game until you click Update / Install.",
        ["Application du patch {0}…"] = "Applying patch {0}…",
        ["Mise à jour impossible : {0}"] = "Update failed: {0}",
        ["Le mod n'est pas à jour dans le jeu. Va dans État de la configuration et clique « Mettre à jour le mod »."] = "The mod is not up to date in the game. Go to Setup and click \"Update the mod\".",
        ["Installer dans le jeu"] = "Install into the game",
        ["Mod installé dans le jeu (dinput8 + Mods\\Bs1AP)."] = "Mod installed into the game (dinput8 + Mods\\Bs1AP).",
        ["Mod déjà à jour dans le jeu."] = "Mod already up to date in the game.",
        ["Mod in-jeu (dinput8.dll)"] = "In-game mod (dinput8.dll)",
        ["Livré avec le client : {0}"] = "Shipped with the client: {0}",
        ["bioshock.apworld absent à côté du client."] = "bioshock.apworld is missing next to the client.",
        ["Étape {0} sur {1}"] = "Step {0} of {1}",
        ["Installer Archipelago 0.6.2"] = "Install Archipelago 0.6.2",
        ["Installer l'apworld"] = "Install the apworld",
        ["Rassembler les YAML"] = "Gather the YAMLs",
        ["Générer le multimonde"] = "Generate the multiworld",
        ["Ouvrir la room"] = "Open the room",
        ["C'est parti"] = "Ready",
        ["BioShock a besoin d'Archipelago 0.6.2. Indique le dossier qui contient ArchipelagoGenerate.exe, ou Generate.py si c'est une installation source."] = "BioShock needs Archipelago 0.6.2. Point at the folder that contains ArchipelagoGenerate.exe, or Generate.py for a source install.",
        ["Parcourir..."] = "Browse...",
        ["Page de téléchargement 0.6.2"] = "0.6.2 download page",
        ["Archipelago trouvé : {0}"] = "Archipelago found: {0}",
        ["ArchipelagoGenerate.exe ou Generate.py est introuvable dans ce dossier."] = "ArchipelagoGenerate.exe or Generate.py was not found in this folder.",
        ["Indique d'abord le dossier d'Archipelago."] = "Point at the Archipelago folder first.",
        ["apworld BioShock installé et identique à celui du client."] = "The BioShock apworld is installed and matches the client.",
        ["Une autre copie de l'apworld est installée. Remplace-la."] = "A different apworld copy is installed. Replace it.",
        ["apworld pas encore installé."] = "The apworld is not installed yet.",
        ["L'apworld apprend BioShock à Archipelago. Le client installe la copie qu'il embarque dans custom_worlds."] = "The apworld teaches BioShock to Archipelago. The client installs the copy it carries into custom_worlds.",
        ["Ouvrir custom_worlds"] = "Open custom_worlds",
        ["apworld BioShock installé."] = "BioShock apworld installed.",
        ["Impossible d'installer l'apworld : {0}"] = "Could not install the apworld: {0}",
        ["Ajoute le YAML de chaque joueur. Le tien est ajouté quand tu l'enregistres dans Rejoindre."] = "Add every player's YAML. Yours is added when you save it on Join.",
        ["Ajouter des YAML..."] = "Add YAMLs...",
        ["Retirer"] = "Remove",
        ["{0} YAML, dont {1} pour BioShock."] = "{0} YAML, including {1} for BioShock.",
        ["Archipelago mélange les objets et écrit un fichier AP_xxxx.zip. Le détail passe dans le journal de la page Partie."] = "Archipelago shuffles the items and writes an AP_xxxx.zip. The detail goes to the Game page log.",
        ["Aucune partie générée pour l'instant."] = "No seed generated yet.",
        ["Multimonde généré : {0}"] = "Multiworld generated: {0}",
        ["La génération a échoué : {0}"] = "Generation failed: {0}",
        ["Envoie le zip sur archipelago.gg, ou lance le serveur sur ce PC. Le port habituel est 38281."] = "Upload the zip to archipelago.gg, or start the server on this PC. The usual port is 38281.",
        ["Ouvrir la page d'upload"] = "Open the upload page",
        ["Afficher le zip"] = "Show the zip",
        ["Serveur local"] = "Local server",
        ["Génère d'abord le multimonde."] = "Generate the multiworld first.",
        ["Serveur local lancé. Adresse : localhost"] = "Local server started. Address: localhost",
        ["Impossible de lancer le serveur : {0}"] = "Could not start the server: {0}",
        ["La room peut accueillir les joueurs. Pour jouer, ouvre Partie et rejoins avec le même nom de slot."] = "The room can take players. To play, open Game and join with the same slot name.",
        ["Aller à la partie"] = "Go to the game",
        ["Retour"] = "Back",
        ["Suivant"] = "Next",
        ["Dossier d'Archipelago"] = "Archipelago folder",
        ["SESSION EN COURS"] = "CURRENT SESSION",
        ["Ouvrir le dossier des journaux"] = "Open the log folder",
        ["Journal"] = "Log",
        ["Actualiser"] = "Refresh",
        ["Continuer"] = "Continue",
        ["Retour à l'accueil"] = "Back home",
        ["Terminé"] = "Done",
        ["Configurer les réglages Archipelago"] = "Configure the Archipelago options",
        ["Archipelago appelle ces réglages un YAML : un petit fichier texte qui décrit comment se joue ton BioShock. Chaque joueur d'un multimonde en a un, et l'hôte en a besoin avant de générer la partie."] = "Archipelago calls these options a YAML: a small text file that describes how your BioShock plays. Every player in a multiworld has one, and the host needs it before generating.",
        ["Enregistre le fichier et envoie-le à la personne qui héberge. Si c'est toi, il sera ajouté à la page Héberger. Les objets reçus sont injectés en jeu via le mod."] = "Save the file and send it to the host. If that is you, it is added on the Host page. Received items are injected in-game by the mod.",
        ["Envoyer ton YAML à l'hôte"] = "Send your YAML to the host",
        ["Ton fichier de réglages est prêt. Envoie-le à la personne qui héberge. Si c'est toi, il est déjà dans la liste de la page Héberger un multimonde."] = "Your options file is ready. Send it to the host. If that is you, it is already in the Host a multiworld list.",
        ["Fichier enregistré"] = "Saved file",
        ["Enregistrer sous..."] = "Save as...",
        ["Copier le texte"] = "Copy the text",
        ["Afficher dans l'explorateur"] = "Show in Explorer",
        ["Rejoindre la partie"] = "Join the game",
        ["L'hôte t'a renvoyé l'adresse de la room, par exemple archipelago.gg:38281. Le client s'y connecte. Les checks se suivent dans Partie : le jeu ne reçoit pas encore les objets dans l'inventaire."] = "The host sent you the room address, for example archipelago.gg:38281. The client connects to it. Checks are tracked on Game: received items still do not enter the inventory.",
        ["Adresse de la room"] = "Room address",
        ["localhost, ou archipelago.gg suivi du port."] = "localhost, or archipelago.gg followed by the port.",
        ["Tout est prêt !"] = "All set!",
        ["En jeu"] = "In game",
        ["1. Lance BioShock. Le mod dinput8.dll est déjà à côté de BioshockHD.exe."] = "1. Launch BioShock Remastered. The dinput8.dll mod is already next to BioshockHD.exe.",
        ["2. Ramasse les pickups et les stations. La page Partie envoie le check, ou tu le coches à la main."] = "2. Pick up the pickups and stations. The Game page sends the check, or you send it yourself.",
        ["3. Un objet reçu s'affiche dans Partie et est donné en jeu par le mod."] = "3. A received item shows on Game and is granted in-game by the mod.",
        ["BIOSHOCK REMASTERED • RANDOMIZER ARCHIPELAGO"] = "BIOSHOCK REMASTERED • ARCHIPELAGO RANDOMIZER",
        ["Choisis Rejoindre un multimonde ou Héberger un multimonde dans le menu de gauche pour commencer."] = "Choose Join a multiworld or Host a multiworld in the left menu to start.",
        ["La génération se fait avec ton installation d'Archipelago 0.6.2. La progression est sauvegardée : tu peux fermer le client et revenir."] = "Generation uses your Archipelago 0.6.2 install. Progress is saved: you can close the client and come back.",
        ["Ouvrir le dossier"] = "Open the folder",
        ["Mises à jour"] = "Updates",
        ["Rechercher des mises à jour"] = "Check for updates",
        ["Cherche une nouvelle mise à jour du client."] = "Looks for a new client update.",
        ["Recherche en cours..."] = "Checking...",
        ["Mettre à jour"] = "Update",
        ["Plus tard"] = "Later",
        ["Les nouveautés ajoutées par la dernière mise à jour du client."] = "What the latest client update added.",
        ["Installer un patch téléchargé à la main"] = "Install a manually downloaded patch",
        ["Dépose le zip du patch (bs1ap_patch_X.zip) dans le dossier « Patchs » à côté du lanceur : il est proposé tout de suite, puis rangé dans « installés »."] = "Drop the patch zip (bs1ap_patch_X.zip) into the \"Patchs\" folder next to the launcher: it is offered right away, then moved to \"installés\".",
        ["Rechercher des mises à jour télécharge depuis GitHub (comme RE8). Ou dépose un zip bs1ap_patch_X.zip dans « Patchs » à côté du lanceur."] = "Check for updates downloads from GitHub (like RE8). Or drop a bs1ap_patch_X.zip into \"Patchs\" next to the launcher.",
        ["Ouvrir le dossier des patchs"] = "Open the patches folder",
        ["Vider les vieux patchs"] = "Clear old patches",
        ["Vider les vieux patchs ({0})"] = "Clear old patches ({0})",
        ["Aucun vieux patch à supprimer."] = "No old patches to delete.",
        ["{0} vieux patch(s) dans installés."] = "{0} old patch(es) in installés.",
        ["DERNIÈRE MISE À JOUR"] = "LATEST UPDATE",
        ["Version installée : {0}"] = "Installed version: {0}",
        ["Aucune mise à jour listée."] = "No update listed.",
        ["Le client est à jour (version {0})."] = "The client is up to date (version {0}).",
        ["Mise à jour disponible : version {0}"] = "Update available: version {0}",
        ["   (installée : {0})"] = "   (installed: {0})",
        ["Patch trouvé dans le dossier des patchs : version {0}"] = "Patch found in the patches folder: version {0}",
        ["BioShock Remastered est lancé. Ferme le jeu avant de mettre à jour."] = "BioShock Remastered is running. Close the game before updating.",
        ["Ce patch ({0}) est plus ancien que le client actuel ({1}). Installation annulée pour ne pas baisser la version."] = "This patch ({0}) is older than the current client ({1}). Install cancelled so the version is not lowered.",
        ["Patch introuvable : {0}"] = "Patch not found: {0}",
        ["Patch altéré ou corrompu : SHA256 du zip ne correspond pas. Rien n'a été installé."] = "Patch tampered or corrupt: the zip SHA256 does not match. Nothing was installed.",
        ["Ce zip n'est pas un patch du client BioShock Remastered (patch.json absent)."] = "This zip is not a BioShock Remastered client patch (patch.json missing).",
        ["Ce zip n'est pas un patch du client BioShock Remastered (dll, apworld ou lanceur absent)."] = "This zip is not a BioShock Remastered client patch (dll, apworld or launcher missing).",
        ["DLL du jeu mise à jour. Relance BioShock Remastered. "] = "Game DLL updated. Restart BioShock Remastered. ",
        ["DLL non copiée : le jeu est introuvable. "] = "DLL not copied: the game was not found. ",
        ["apworld mis à jour dans Archipelago. "] = "apworld updated in Archipelago. ",
        ["apworld copié à côté du client. "] = "apworld copied next to the client. ",
        ["Client mis à jour en version {0}. "] = "Client updated to version {0}. ",
        ["Le lanceur a aussi été mis à jour : il va redémarrer."] = "The launcher was updated too: it will restart.",
        ["Supprimer {0} zip déjà appliqué(s) ?\n\nLe client et le mod en jeu restent inchangés."] = "Delete {0} already-applied zip(s)?\n\nThe client and the in-game mod stay unchanged.",
        ["Fichier de mises à jour introuvable : {0}"] = "Update file not found: {0}",
        ["Vérification des mises à jour impossible : {0}"] = "Could not check for updates: {0}",
        ["Aucune source de mises à jour (dossier « {0} » introuvable)."] = "No update source (folder \"{0}\" not found).",
        ["Source : {0}"] = "Source: {0}",
        ["Patch absent du dépôt des mises à jour : {0}"] = "Patch missing from the update repository: {0}",
        ["aucune release avec {0} dans {1}"] = "no release with {0} in {1}",
        ["dépôt des mises à jour inaccessible [{0}]"] = "update repository unreachable [{0}]",
        ["GitHub limite les vérifications pour l'instant, réessaie plus tard [{0}]"] = "GitHub is rate-limiting checks for now, try again later [{0}]",
        ["GitHub a répondu {0}"] = "GitHub responded {0}",
        ["DLL écrite en dinput8.dll.new (fichier verrouillé). "] = "DLL written as dinput8.dll.new (file locked). ",
        ["{0}  ·  {1} vieux patch(s) (installés + cache AppData)"] = "{0}  ·  {1} old patch(es) (installés + AppData cache)",
        ["Rattrapage : {0} objet(s) en attente (reçus hors ligne)."] = "Catch-up: {0} item(s) pending (received while offline).",
        ["Jeu prêt — rattrapage de {0} objet(s)."] = "Game ready — catching up {0} item(s).",
        ["{0} check(s) en attente rechargé(s) depuis le disque."] = "{0} pending check(s) reloaded from disk.",
        ["Lecture checks en attente échouée : {0}"] = "Reading pending checks failed: {0}",
        ["Sauvegarde checks en attente échouée : {0}"] = "Saving pending checks failed: {0}",
        ["Sauvegarde progression échouée : {0}"] = "Saving progress failed: {0}",
        ["Check confirmé : {0}"] = "Check confirmed: {0}",
        ["Check envoyé (attente confirmation) : {0}"] = "Check sent (awaiting confirmation): {0}",
        ["Check non confirmé, nouvel essai {0}/{1} : {2}"] = "Check not confirmed, retry {0}/{1}: {2}",
        ["Reconnexion : {0} check(s) non confirmé(s) à renvoyer."] = "Reconnect: {0} unconfirmed check(s) to resend.",
        ["Reconnexion : {0} check(s) déjà confirmé(s) par la room."] = "Reconnect: {0} check(s) already confirmed by the room.",
        ["{0} check(s) en attente appartiennent à une autre seed/slot (conservés)."] = "{0} pending check(s) belong to another seed/slot (kept).",
        ["{0} check(s) en attente d'envoi (sauvegardé(s))."] = "{0} check(s) waiting to be sent (saved).",
        ["Hors ligne : {0} check(s) gardé(s) sur disque, envoi à la reconnexion."] = "Offline: {0} check(s) kept on disk, will be sent on reconnect.",
        ["Jeu relancé : {0} objet(s) non livré(s) remis en file."] = "Game restarted: {0} undelivered item(s) re-queued.",
        ["Resync inventaire : tous les objets reçus vont être redonnés."] = "Inventory resync: all received items will be given again.",
        ["Reconnexion dans {0} s (essai {1})…"] = "Reconnecting in {0} s (try {1})…",
        ["Reconnecté à la room."] = "Reconnected to the room.",
        ["Reconnexion échouée : {0}"] = "Reconnect failed: {0}",
        ["ATTENTION : {0} reçu mais non livrable en jeu ({1}). Signale-le avec le rapport de bug."] = "WARNING: {0} received but cannot be delivered in game ({1}). Please report it with a bug report.",
        ["non grantable"] = "not grantable",
        ["classe absente"] = "class missing",
    };
}
