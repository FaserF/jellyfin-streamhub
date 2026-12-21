    // ---------------------------------------------------------------- i18n ---

    // Set from the server's language option: 'de', 'fr' or 'en' force a language,
    // anything else follows Jellyfin's display language (the web client puts
    // it on <html lang>), then the browser's.
    var forcedLanguage = null;

    function isGerman() {
        if (forcedLanguage === 'de') { return true; }
        if (forcedLanguage === 'en' || forcedLanguage === 'fr') { return false; }
        var lang = (document.documentElement.getAttribute('lang')
            || (navigator && (navigator.language || navigator.userLanguage))
            || 'en');
        return /^de/i.test(lang);
    }

    function isFrench() {
        if (forcedLanguage === 'fr') { return true; }
        if (forcedLanguage === 'en' || forcedLanguage === 'de') { return false; }
        var lang = (document.documentElement.getAttribute('lang')
            || (navigator && (navigator.language || navigator.userLanguage))
            || 'en');
        return /^fr/i.test(lang);
    }

    var STRINGS = {
        de: {
            fabTitle: 'KI-Suche',
            title: 'KI-Suche',
            close: 'Schließen',
            back: 'Zurück',
            search: 'Suchen',
            surprise: 'Überrasch mich',
            collection: 'Sammlung erstellen',
            helpMe: 'Hilf mir auswählen',
            placeholder: 'Beschreibe, worauf du Lust hast...',
            collectionPlaceholder: 'Beschreibe eine Sammlung, z.B. regnerischer Sonntagnachmittag',
            recent: 'Letzte Suchen',
            clear: 'Verlauf leeren',
            emptyTitle: 'Frag in deinen eigenen Worten',
            emptyBody: 'Beschreibe eine Stimmung, ein Genre oder einen Abend. Oder lass die Buttons entscheiden.',
            examples: ['spannend und kurz, wie Sicario', 'eine Wohlfühl-Komödie der 90er', 'visuell beeindruckende Sci-Fi mit Plottwist'],
            movies: function (n) { return n + (n === 1 ? ' Titel' : ' Titel'); },
            noMatches: 'Nichts in deiner Mediathek passt dazu. Bitte formuliere es anders.',
            unavailable: 'KI-Suche ist momentan nicht verfügbar.',
            disabled: 'KI-Suche ist nicht konfiguriert.',
            timeout: 'Zeitüberschreitung des KI-Dienstes. Bitte versuche es erneut.',
            more: 'Mehr davon',
            searchAgain: 'Erneut suchen',
            savePlaceholder: 'Name der Sammlung',
            save: 'Speichern',
            saveResults: 'In Playlist speichern',
            saving: 'Wird gespeichert...',
            saved: function (name) { return 'Gespeichert in ' + name; },
            saveFailed: 'Playlist konnte nicht erstellt werden.',
            surprising: 'Finde eine Überraschung...',
            loading: ['Verstehe deine Anfrage...', 'Durchsuche deine Mediathek...', 'Wähle die besten Treffer...'],
            preparing: 'Überlege passende Fragen...',
            refine: 'Ein paar Fragen zum Eingrenzen',
            personalize: 'An meinen Geschmack anpassen',
            scopeMovies: 'Filme',
            scopeTv: 'Serien',
            deleteEntry: 'Löschen',
            q1: 'Was für ein Abend soll es werden?',
            q1opts: [['easy', 'Entspannt'], ['intense', 'Spannend'], ['beautiful', 'Bildgewaltig'], ['funny', 'Lustig'], ['dark', 'Düster']],
            q2: 'Wie viel Zeit hast du?',
            q2opts: [['short', 'Unter 90 Min.'], ['normal', 'Rund 2 Stunden'], ['any', 'Egal']],
            q3: 'Schon gesehen?',
            q3opts: [['unseen', 'Etwas Neues'], ['rewatch', 'Lieblingsfilm wiederholen']],
            go: 'Finden',
            rowTitle: 'KI-Empfehlungen',
            rowSub: function (q) { return 'Passend zu \u201e' + q + '\u201c nach Bedeutung (semantisch)'; },
            rowLoading: 'Durchsuche Mediathek & erstelle KI-Empfehlungen...',
            noTitleMatchesBanner: function (q) { return 'Keine direkten Treffer für \u201e' + q + '\u201c \u2014 hier sind passende KI-Empfehlungen aus deiner Mediathek:'; },
            typeMovie: 'Film',
            typeSeries: 'Serie',
            typeEpisode: 'Episode'
        },
        en: {
            fabTitle: 'AI search',
            title: 'AI search',
            close: 'Close',
            back: 'Back',
            search: 'Search',
            surprise: 'Surprise me',
            collection: 'Create collection',
            helpMe: 'Help me choose',
            placeholder: 'Describe what you feel like watching',
            collectionPlaceholder: 'Describe a collection, e.g. rainy Sunday afternoon',
            recent: 'Recent',
            clear: 'Clear',
            emptyTitle: 'Ask in your own words',
            emptyBody: 'Describe a mood, a vibe, a night in. Or let the buttons decide.',
            examples: ['tense and short, like Sicario', 'a feel-good 90s comedy', 'visually stunning sci-fi'],
            movies: function (n) { return n + (n === 1 ? ' film' : ' films'); },
            noMatches: 'Nothing in your library fits that. Try rephrasing.',
            unavailable: 'AI search is unavailable right now.',
            disabled: 'AI search is not configured.',
            timeout: 'The AI service timed out. Try again.',
            more: 'More like this',
            searchAgain: 'Search again',
            savePlaceholder: 'Collection name',
            save: 'Save',
            saveResults: 'Save to playlist',
            saving: 'Saving',
            saved: function (name) { return 'Saved to ' + name; },
            saveFailed: 'Could not create the playlist.',
            surprising: 'Finding something unexpected',
            loading: ['Understanding your request', 'Searching your library', 'Choosing the best matches'],
            preparing: 'Thinking of the right questions',
            refine: 'A few questions to narrow it down',
            personalize: 'Personalize to my taste',
            scopeMovies: 'Movies',
            scopeTv: 'TV Shows',
            deleteEntry: 'Delete',
            q1: 'What kind of night is it?',
            q1opts: [['easy', 'Easy'], ['intense', 'Intense'], ['beautiful', 'Beautiful'], ['funny', 'Funny'], ['dark', 'Dark']],
            q2: 'How much time?',
            q2opts: [['short', 'Under 90 min'], ['normal', 'Around 2 hours'], ['any', "Doesn't matter"]],
            q3: 'Seen it already?',
            q3opts: [['unseen', 'Something new'], ['rewatch', 'Can rewatch a favorite']],
            go: 'Find it',
            rowTitle: 'AI Search',
            rowSub: function (q) { return 'related to \u201c' + q + '\u201d by meaning, not by title'; },
            rowLoading: 'Looking for titles related by meaning...',
            noTitleMatchesBanner: function (q) { return 'No direct title matches for \u201c' + q + '\u201d \u2014 here are AI recommendations from your library:'; },
            typeMovie: 'Movie',
            typeSeries: 'Series',
            typeEpisode: 'Episode'
        },
        fr: {
            fabTitle: 'Recherche IA',
            title: 'Recherche IA',
            close: 'Fermer',
            back: 'Retour',
            search: 'Rechercher',
            surprise: 'Surprends-moi',
            collection: 'Créer une collection',
            helpMe: 'Aide-moi à choisir',
            placeholder: 'Décrivez ce que vous avez envie de regarder',
            collectionPlaceholder: 'Décrivez une collection, ex. dimanche pluvieux',
            recent: 'Récent',
            clear: 'Effacer',
            emptyTitle: 'Demandez avec vos mots',
            emptyBody: 'Décrivez une envie, une ambiance, une soirée. Ou laissez les boutons choisir.',
            examples: ['tendu et court, comme Sicario', 'une comédie feel-good des années 90', 'de la SF visuellement magnifique'],
            movies: function (n) { return n + (n === 1 ? ' film' : ' films'); },
            noMatches: 'Rien dans votre bibliothèque ne correspond. Reformulez.',
            unavailable: 'La recherche IA est indisponible pour le moment.',
            disabled: "La recherche IA n'est pas configurée.",
            timeout: 'Le service IA a expiré. Réessayez.',
            more: 'Plus comme ça',
            searchAgain: 'Relancer',
            savePlaceholder: 'Nom de la collection',
            save: 'Enregistrer',
            saveResults: 'Enregistrer en playlist',
            saving: 'Enregistrement',
            saved: function (name) { return 'Enregistré dans ' + name; },
            saveFailed: 'Impossible de créer la playlist.',
            surprising: 'Je cherche une surprise',
            loading: ['Je comprends votre demande', 'Je parcours votre bibliothèque', 'Je choisis les meilleurs films'],
            preparing: 'Je prépare les bonnes questions',
            refine: 'Quelques questions pour affiner',
            personalize: 'Selon mes goûts',
            scopeMovies: 'Films',
            scopeTv: 'Séries',
            deleteEntry: 'Supprimer',
            q1: 'Quelle soirée ?',
            q1opts: [['easy', 'Détente'], ['intense', 'Intense'], ['beautiful', 'Beau'], ['funny', 'Drôle'], ['dark', 'Sombre']],
            q2: 'Combien de temps ?',
            q2opts: [['short', 'Moins de 90 min'], ['normal', 'Environ 2 h'], ['any', 'Peu importe']],
            q3: 'Déjà vu ?',
            q3opts: [['unseen', 'Du nouveau'], ['rewatch', 'Un favori à revoir']],
            go: 'Trouver',
            rowTitle: 'Recherche IA',
            rowSub: function (q) { return 'liés à \u00ab\u00a0' + q + '\u00a0\u00bb par le sens, pas par le titre'; },
            rowLoading: 'Recherche de titres liés par le sens...',
            noTitleMatchesBanner: function (q) { return 'Aucun r\u00e9sultat direct pour \u00ab ' + q + ' \u00bb \u2014 voici des recommandations IA de votre m\u00e9diath\u00e8que :'; },
            typeMovie: 'Film',
            typeSeries: 'Série',
            typeEpisode: 'Épisode'
        }
    };

    function t() {
        if (isGerman()) { return STRINGS.de; }
        if (isFrench()) { return STRINGS.fr; }
        return STRINGS.en;
    }

    function interviewPrompt(a) {
        var de = isGerman();
        var fr = isFrench();
        var mood = {
            easy: de ? 'leicht und entspannt' : (fr ? 'l\u00e9ger et d\u00e9tendu' : 'easy-going and relaxing'),
            intense: de ? 'intensiv und packend' : (fr ? 'intense et prenant' : 'intense and gripping'),
            beautiful: de ? 'visuell bildgewaltig' : (fr ? 'visuellement magnifique' : 'visually beautiful'),
            funny: de ? 'lustig' : (fr ? 'dr\u00f4le' : 'funny'),
            dark: de ? 'd\u00fcster' : (fr ? 'sombre' : 'dark')
        }[a.mood];
        var time = {
            short: de ? 'unter 90 Minuten' : (fr ? 'moins de 90 minutes' : 'under 90 minutes'),
            normal: de ? 'rund zwei Stunden' : (fr ? 'environ deux heures' : 'about two hours'),
            any: ''
        }[a.time];
        var parts = [];
        if (mood) { parts.push(mood); }
        if (time) { parts.push(time); }
        var joined = parts.join(', ');
        var intro = de ? 'Ein Film, der ' : (fr ? 'Un film ' : 'A movie that is ');
        var fallback = de ? 'mir gef\u00e4llt' : (fr ? 'que je vais aimer' : "I'll enjoy");
        return intro + (joined || fallback) + '.';
    }

    function relTime(iso) {
        var de = isGerman();
        var fr = isFrench();
        var s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
        if (s < 60) { return de ? 'gerade eben' : (fr ? "à l'instant" : 'just now'); }
        var m = Math.floor(s / 60);
        if (m < 60) { return m + ' min'; }
        var h = Math.floor(m / 60);
        if (h < 24) { return h + ' h'; }
        return Math.floor(h / 24) + (de ? ' T' : (fr ? ' j' : 'd'));
    }

    function locale() {
        if (isGerman()) { return 'de'; }
        if (isFrench()) { return 'fr'; }
        return 'en';
    }

    // ------------------------------------------------------------- helpers ---

    function api() { return window.ApiClient; }
    function locale() { return isFrench() ? 'fr' : 'en'; }

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    function capFirst(x) {
        x = (x || '').trim();
        return x ? x.charAt(0).toUpperCase() + x.slice(1) : x;
    }

    function imageUrl(id) {
        try { return api().getImageUrl(id, { type: 'Primary', maxHeight: 330, quality: 90 }); }
        catch (e) { return ''; }
    }

    function navigate(id) {
        var a = api();
        var serverId = a && a.serverId ? a.serverId() : '';
        var route = 'details?id=' + id + (serverId ? '&serverId=' + serverId : '');
        try {
            if (window.Dashboard && typeof Dashboard.navigate === 'function') { Dashboard.navigate(route); return; }
        } catch (e) { /* fall through */ }
        window.location.hash = '#/' + route;
    }

    function ready(cb) {
        var tries = 0;
        var timer = setInterval(function () {
            tries++;
            var a = api();
            if (a && typeof a.accessToken === 'function' && a.accessToken()) { clearInterval(timer); cb(); }
            else if (tries > 120) { clearInterval(timer); }
        }, 800);
    }

    // ------------------------------------------------------------- network ---

    function recommend(opts) {
        var body = { prompt: opts.prompt || '', locale: locale(), mode: opts.server || 'normal', personalize: prefs.personalize, scope: prefs.scope };
        if (typeof opts.includeWatched === 'boolean') { body.includeWatched = opts.includeWatched; }
        if (opts.excludeItemIds && opts.excludeItemIds.length) { body.excludeItemIds = opts.excludeItemIds; }
        return api().ajax({ type: 'POST', url: api().getUrl('AiSearch/Recommend'), data: JSON.stringify(body), contentType: 'application/json', dataType: 'json' });
    }

    function getInterview(prompt) {
        return api().ajax({
            type: 'POST', url: api().getUrl('AiSearch/Interview'),
            data: JSON.stringify({ prompt: prompt, locale: locale() }), contentType: 'application/json', dataType: 'json'
        }).then(function (r) { return (r && r.questions) || []; });
    }

    function loadHistory() {
        return api().ajax({ type: 'GET', url: api().getUrl('AiSearch/History'), dataType: 'json' })
            .then(function (r) { return (r && r.entries) || []; })
            .catch(function () { return []; });
    }

    function deleteHistory(id) {
        var url = api().getUrl('AiSearch/History' + (id ? '/' + encodeURIComponent(id) : ''));
        return api().ajax({ type: 'DELETE', url: url }).catch(function () { });
    }

    function createPlaylist(name, itemIds) {
        return api().ajax({
            type: 'POST', url: api().getUrl('AiSearch/Playlist'),
            data: JSON.stringify({ name: name, itemIds: itemIds }), contentType: 'application/json', dataType: 'json'
        });
    }

    // --------------------------------------------------------------- icons ---

    var IC = {
        sparkle: '<svg class="ais-ic" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M12 2.2l1.7 5.6a3 3 0 0 0 2 2L21.4 12l-5.7 1.7a3 3 0 0 0-2 2L12 21.8l-1.7-5.7a3 3 0 0 0-2-2L2.6 12l5.7-1.7a3 3 0 0 0 2-2z"/></svg>',
        close: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>',
        back: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M15 5l-7 7 7 7"/></svg>',
        dice: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true"><rect x="4" y="4" width="16" height="16" rx="4.5"/><circle cx="9" cy="9" r="1.15" fill="currentColor" stroke="none"/><circle cx="15" cy="9" r="1.15" fill="currentColor" stroke="none"/><circle cx="9" cy="15" r="1.15" fill="currentColor" stroke="none"/><circle cx="15" cy="15" r="1.15" fill="currentColor" stroke="none"/></svg>',
        layers: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linejoin="round" aria-hidden="true"><path d="M12 3.4l8.4 4.2-8.4 4.2-8.4-4.2z"/><path d="M3.6 12l8.4 4.2 8.4-4.2"/><path d="M3.6 16.2l8.4 4.2 8.4-4.2" opacity=".5"/></svg>',
        wand: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><path d="M6 18L15 9"/><path d="M15.5 3.6l.9 2.5 2.5.9-2.5.9-.9 2.5-.9-2.5-2.5-.9 2.5-.9z" fill="currentColor" stroke="none"/></svg>',
        clock: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true"><circle cx="12" cy="12" r="8"/><path d="M12 8v4l2.8 1.7"/></svg>',
        send: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5 12h13M13 6l6 6-6 6"/></svg>',
        help: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 14.5a2 2 0 0 1-2 2H9l-4 3.5V6a2 2 0 0 1 2-2h11a2 2 0 0 1 2 2z"/></svg>',
        chev: '<svg class="ais-ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M9 5l7 7-7 7"/></svg>'
    };

