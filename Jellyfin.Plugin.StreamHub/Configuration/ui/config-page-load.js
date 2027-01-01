(function (ns) {
    "use strict";
    var pluginId = "aaf63d7c-95e2-4cda-a6fc-7fbea2b90f8a";

    function escapeHtml(val) {
        if (val === null || val === undefined) return "";
        return String(val)
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }

    function safeHttpsUrl(val) {
        if (val === null || val === undefined) return "";
        var s = String(val).trim();
        if (!s) return "";
        if (/^https?:\/\//i.test(s)) return s;
        if (s.charAt(0) === "/" && s.charAt(1) !== "/") return s;
        return "";
    }

    function h(tag, attrs, children) {
        var el = attrs && attrs.is ? document.createElement(tag, { is: attrs.is }) : document.createElement(tag);
        if (attrs) {
            Object.keys(attrs).forEach(function (k) {
                var v = attrs[k];
                if (v === null || v === undefined || v === false) return;
                if (k === "className") el.className = v;
                else if (k === "text") el.textContent = String(v);
                else if (k === "checked" || k === "disabled" || k === "selected") el[k] = Boolean(v);
                else el.setAttribute(k, v === true ? "" : String(v));
            });
        }
        if (children) {
            (Array.isArray(children) ? children : [children]).forEach(function (c) {
                if (c === null || c === undefined || c === false) return;
                el.appendChild(typeof c === "string" || typeof c === "number" ? document.createTextNode(String(c)) : c);
            });
        }
        return el;
    }

    function appendStatusRows(target, rows) {
        var nodes = [];
        rows.forEach(function (pair, i) {
            if (i > 0) nodes.push(document.createElement("br"));
            nodes.push(h("strong", { text: pair[0] + ": " }));
            nodes.push(document.createTextNode(String(pair[1])));
        });
        target.replaceChildren.apply(target, nodes);
    }

            function toggleSection(chkId, sectionId) {
                var chk = document.querySelector("#" + chkId);
                var sec = document.querySelector("#" + sectionId);
                if (chk && sec) {
                    sec.style.display = chk.checked ? "block" : "none";
                }
            }

            function updateRezeroModeVisibility(mode) {
                var customDiv = document.querySelector("#containerTargetSeriesPath");
                var standDiv = document.querySelector("#containerStandaloneLibraryPath");
                if (customDiv && standDiv) {
                    customDiv.style.display = mode === "SpecialSeason" ? "block" : "none";
                    standDiv.style.display = mode === "StandaloneSeries" ? "block" : "none";
                }
            }

            function loadConfig(page) {
                Dashboard.showLoadingMsg();
                ApiClient.getPluginConfiguration(pluginId).then(function (config) {
                    // Global
                    page.querySelector("#chkOfferAllQualitiesInPlayer").checked = config.OfferAllQualitiesInPlayer !== false;
                    if (page.querySelector("#chkDeprioritizeWatermarkedSources")) page.querySelector("#chkDeprioritizeWatermarkedSources").checked = config.DeprioritizeWatermarkedSources !== false;
                    if (page.querySelector("#txtWatermarkedProvidersOrHosts")) page.querySelector("#txtWatermarkedProvidersOrHosts").value = typeof config.WatermarkedProvidersOrHosts === "string" ? config.WatermarkedProvidersOrHosts : "zoko,hianime,hianime.at,hianime.fm";
                    page.querySelector("#chkEnableAutoSync").checked = config.EnableAutoSync !== false;
                    page.querySelector("#txtSyncIntervalHours").value = config.SyncIntervalHours || 12;
                    page.querySelector("#chkAutoRegisterLibraryPath").checked = config.AutoRegisterLibraryPath !== false;
                    page.querySelector("#txtDedicatedStoragePath").value = config.DedicatedStoragePath || "";
                    page.querySelector("#txtPublicServerUrl").value = config.PublicServerUrl || "";
                    page.querySelector("#txtDefaultTargetLibraryPath").value = config.DefaultTargetLibraryPath || "";

                    // Re:Zero
                    page.querySelector("#chkEnableRezero").checked = config.EnableRezero === true;
                    page.querySelector("#selectIntegrationMode").value = config.IntegrationMode || "SpecialSeason";
                    page.querySelector("#txtTargetSeriesPath").value = config.TargetSeriesPath || "";
                    page.querySelector("#txtStandaloneLibraryPath").value = config.StandaloneLibraryPath || "";
                    page.querySelector("#selectSyncMode").value = config.SyncMode || "Stream";
                    page.querySelector("#selectStreamFormat").value = config.StreamFormat || "direct_mp4";
                    page.querySelector("#selectPreferredLanguage").value = config.PreferredLanguage || "jp";
                    page.querySelector("#selectPreferredCaptions").value = config.PreferredCaptions || "cc";
                    page.querySelector("#txtApiBaseUrl").value = config.ApiBaseUrl || "https://rezeroperfect.run/";

                    // One Pace
                    page.querySelector("#chkEnableOnePace").checked = config.EnableOnePace === true;
                    page.querySelector("#selectOnePaceMode").value = config.OnePaceIntegrationMode || "StandaloneSeries";
                    page.querySelector("#txtOnePaceTargetDirectory").value = config.OnePaceTargetLibraryPath || "";
                    page.querySelector("#selectOnePaceQuality").value = String(config.OnePacePreferredQuality || 1080);
                    page.querySelector("#selectOnePaceLanguage").value = config.OnePaceLanguage || "sub";
                    page.querySelector("#txtOnePacePixeldrainApiKey").value = config.OnePacePixeldrainApiKey || "";

                    // Naruto Kai
                    page.querySelector("#chkEnableNarutoKai").checked = config.EnableNarutoKai === true;
                    page.querySelector("#txtNarutoKaiTargetDirectory").value = config.NarutoKaiTargetLibraryPath || "";
                    page.querySelector("#selectNarutoKaiLanguage").value = config.NarutoKaiLanguage || "sub";

                    // Bleach Kai
                    page.querySelector("#chkEnableBleachKai").checked = config.EnableBleachKai === true;
                    page.querySelector("#txtBleachKaiTargetDirectory").value = config.BleachKaiTargetLibraryPath || "";
                    page.querySelector("#selectBleachKaiLanguage").value = config.BleachKaiLanguage || "sub";

                    // Consumet
                    page.querySelector("#chkEnableConsumet").checked = config.EnableConsumet === true;
                    page.querySelector("#selectConsumetIntegrationMode").value = config.ConsumetIntegrationMode || "DedicatedLibrary";
                    page.querySelector("#txtConsumetApiUrl").value = config.ConsumetApiUrl || "http://consumet-proxy:3000";
                    page.querySelector("#selectConsumetProvider").value = config.ConsumetProvider || "hianime";
                    page.querySelector("#selectConsumetPreferredAudio").value = config.ConsumetPreferredAudio || "sub";
                    if (page.querySelector("#txtConsumetPreferredTitleLanguage")) page.querySelector("#txtConsumetPreferredTitleLanguage").value = config.ConsumetPreferredTitleLanguage || "en";
                    page.querySelector("#chkConsumetDefaultSubtitles").checked = config.ConsumetEnableSubtitlesByDefault === true;
                    if (page.querySelector("#chkWriteMediaSegmentChapters")) page.querySelector("#chkWriteMediaSegmentChapters").checked = config.WriteMediaSegmentChapters !== false;
                    if (page.querySelector("#chkExtendAnimeOutroToEof")) page.querySelector("#chkExtendAnimeOutroToEof").checked = config.ExtendAnimeOutroToEof !== false;
                    if (page.querySelector("#txtAnimeOutroTailExtensionSeconds")) page.querySelector("#txtAnimeOutroTailExtensionSeconds").value = config.AnimeOutroTailExtensionSeconds !== undefined ? config.AnimeOutroTailExtensionSeconds : 90;
                    if (page.querySelector("#chkTreatShortTrailingRegionsAsOutro")) page.querySelector("#chkTreatShortTrailingRegionsAsOutro").checked = config.TreatShortTrailingRegionsAsOutro === true;
                    if (page.querySelector("#txtShortTrailingOutroMaxSeconds")) page.querySelector("#txtShortTrailingOutroMaxSeconds").value = config.ShortTrailingOutroMaxSeconds !== undefined ? config.ShortTrailingOutroMaxSeconds : 5;
                    page.querySelector("#chkConsumetDynamicDirectEnabled").checked = config.ConsumetDynamicDirectEnabled !== false;
                    page.querySelector("#txtConsumetDynamicDirectProviderMap").value = config.ConsumetDynamicDirectProviderMap || "hianime=zoko,zoro=zoko";
                    page.querySelector("#chkConsumetDynamicDirectFallbackToConsumet").checked = config.ConsumetDynamicDirectFallbackToConsumet !== false;
                    page.querySelector("#txtConsumetDynamicDirectTimeoutSeconds").value = config.ConsumetDynamicDirectTimeoutSeconds !== undefined ? config.ConsumetDynamicDirectTimeoutSeconds : 12;
                    page.querySelector("#txtConsumetAnimeSlugs").value = config.ConsumetSubscribedShows || "";
                    page.querySelector("#chkEnableConsumetTrending").checked = config.EnableConsumetTrending === true;
                    page.querySelector("#selectConsumetTrendingFeed").value = config.ConsumetTrendingFeed || "top-airing";
                    page.querySelector("#txtConsumetTrendingLimit").value = config.ConsumetTrendingLimit || 10;
                    page.querySelector("#txtConsumetTrendingGraceDays").value = config.ConsumetTrendingGraceDays !== undefined ? config.ConsumetTrendingGraceDays : 7;
                    page.querySelector("#txtConsumetMaxTrendingEpisodes").value = config.ConsumetMaxTrendingEpisodes !== undefined ? config.ConsumetMaxTrendingEpisodes : 150;
                    page.querySelector("#txtConsumetMinYear").value = config.ConsumetMinYear !== undefined ? config.ConsumetMinYear : 2012;
                    if (page.querySelector("#chkEnableAnimeKaiGlobalGapFill")) page.querySelector("#chkEnableAnimeKaiGlobalGapFill").checked = config.EnableAnimeKaiGlobalGapFill !== false;
                    if (page.querySelector("#chkEnableAnimeKaiSpecialsFill")) page.querySelector("#chkEnableAnimeKaiSpecialsFill").checked = config.EnableAnimeKaiSpecialsFill !== false;
                    if (page.querySelector("#chkEnableAnimeKaiEnDubSupplement")) page.querySelector("#chkEnableAnimeKaiEnDubSupplement").checked = config.EnableAnimeKaiEnDubSupplement !== false;
                    page.querySelector("#txtConsumetExcludedShows").value = config.ConsumetExcludedShows || "";
                    page.querySelector("#txtConsumetMaxEpisodesPerSeries").value = config.ConsumetMaxEpisodesPerSeries !== undefined ? config.ConsumetMaxEpisodesPerSeries : 0;
                    page.querySelector("#txtConsumetMaxSyncEpisodes").value = config.ConsumetMaxSyncEpisodes !== undefined ? config.ConsumetMaxSyncEpisodes : 0;

                    // Seerr
                    page.querySelector("#txtSeerrUrl").value = config.SeerrUrl || "";
                    page.querySelector("#txtSeerrApiKey").value = config.SeerrApiKey || "";
                    page.querySelector("#chkEnableNotifications").checked = config.EnableNotifications !== false;
                    page.querySelector("#chkEnableArrIndexer").checked = config.EnableArrIndexer !== false;
                    page.querySelector("#txtArrApiKey").value = config.ArrApiKey || "";
                    page.querySelector("#selectArrFulfillmentMode").value = config.ArrFulfillmentMode || "Strm";
                    page.querySelector("#txtArrDownloadPath").value = config.ArrDownloadPath || "";

                    // Movies & TV + Security
                    page.querySelector("#chkEnableMoviesProvider").checked = !!config.EnableMoviesProvider;
                    page.querySelector("#chkEnableTvProvider").checked = !!config.EnableTvProvider;
                    page.querySelector("#txtMovieProvidersPriority").value = config.MovieProvidersPriority || "flixhq,sflix,himovies,goku,dramacool";
                    page.querySelector("#txtMoviesStoragePath").value = config.MoviesStoragePath || "/data/streams/movies";
                    page.querySelector("#txtTvStoragePath").value = config.TvStoragePath || "/data/streams/tv";
                    page.querySelector("#chkEnableTrendingMovies").checked = !!config.EnableTrendingMovies;
                    page.querySelector("#txtTrendingMoviesLimit").value = config.TrendingMoviesLimit || 10;
                    page.querySelector("#chkEnableTrendingTv").checked = !!config.EnableTrendingTv;
                    page.querySelector("#txtTrendingTvLimit").value = config.TrendingTvLimit || 10;
                    page.querySelector("#txtConsumetProxyApiKey").value = config.ConsumetProxyApiKey || "";
                    page.querySelector("#txtStreamSigningSecret").value = config.StreamSigningSecret || "";
                    page.querySelector("#chkEnableVpn").checked = !!config.EnableVpn;
                    page.querySelector("#selectVpnMode").value = config.VpnMode || "Off";
                    page.querySelector("#txtVpnProxyUrl").value = config.VpnProxyUrl || "";
                    page.querySelector("#selectVpnRouteScope").value = config.VpnRouteScope || "UncertainOnly";
                    page.querySelector("#selectVpnPreferredCountry").value = config.VpnPreferredCountry || "CH";
                    page.querySelector("#txtVpnKomodoUrl").value = config.VpnKomodoUrl || "";
                    page.querySelector("#txtVpnKomodoStackId").value = config.VpnKomodoStackId || "";
                    page.querySelector("#txtVpnKomodoApiKey").value = config.VpnKomodoApiKey || "";
                    page.querySelector("#txtVpnKomodoApiSecret").value = config.VpnKomodoApiSecret || "";

                    // CloudStream Parity & Tracker Sync
                    page.querySelector("#chkEnableCloudStreamChannel").checked = config.EnableCloudStreamChannel === true;
                    page.querySelector("#txtCloudStreamEnabledProviders").value = config.CloudStreamEnabledProviders || "hianime,flixhq,sflix,himovies,goku,dramacool";
                    page.querySelector("#chkEnableExtractorFallback").checked = config.EnableExtractorFallback === true;
                    page.querySelector("#txtCloudStreamEnabledExtractors").value = config.CloudStreamEnabledExtractors || "";
                    page.querySelector("#chkEnableTrackerSync").checked = config.EnableTrackerSync === true;
                    page.querySelector("#chkTrackerAutoSubscribe").checked = config.TrackerAutoSubscribe === true;
                    page.querySelector("#txtAniListAccessToken").value = config.AniListAccessToken || "";
                    page.querySelector("#txtMyAnimeListAccessToken").value = config.MyAnimeListAccessToken || "";
                    page.querySelector("#txtSimklAccessToken").value = config.SimklAccessToken || "";
                    page.querySelector("#txtSimklClientId").value = config.SimklClientId || "";
                    page.querySelector("#chkEnableOnDemandDownload").checked = config.EnableOnDemandDownload === true;
                    page.querySelector("#txtOnDemandDownloadPath").value = config.OnDemandDownloadPath || "";

                    // Direct Streaming Channels, Lossless Music & OpenSubsonic
                    var st = config.Streaming || {};
                    page.querySelector("#chkEnableStreamingChannels").checked = st.EnableStreamingChannels === true;
                    page.querySelector("#txtStreamingAllowedUserIds").value = (st.AllowedUserIds || []).join(", ");
                    page.querySelector("#selectStreamingNavMode").value = st.StreamingNavigationMode || "Channels";
                    page.querySelector("#chkEnableOnlineSearch").checked = st.EnableOnlineSearch !== false;
                    page.querySelector("#chkRequireVpnForUncertainProviders").checked = st.RequireVpnForUncertainProviders !== false;
                    page.querySelector("#chkPreferHighestQualityOnSeerrScan").checked = st.PreferHighestQualityOnSeerrScan !== false;
                    page.querySelector("#chkDeduplicateStreamsAcrossProviders").checked = st.DeduplicateStreamsAcrossProviders !== false;
                    page.querySelector("#txtLiveTvCountries").value = st.LiveTvCountries || "DE,AT,CH";
                    page.querySelector("#txtLiveTvVavooProxyUrl").value = st.LiveTvVavooProxyUrl || "";
                    page.querySelector("#txtLiveTvExportPath").value = st.LiveTvExportPath || "";
                    page.querySelector("#txtLiveTvPlaylistUrl").value = ApiClient.getUrl("StreamHub/LiveTv/playlist.m3u");
                    page.querySelector("#chkAnimeProviderFallback").checked = st.AnimeProviderFallback !== false;
                    page.querySelector("#chkPrepareNextEpisode").checked = st.PrepareNextEpisode !== false;
                    page.querySelector("#chkHideAdultContent").checked = st.HideAdultContent !== false;
                    page.querySelector("#chkHideEcchiContent").checked = st.HideEcchiContent !== false;
                    page.querySelector("#chkEnableFilmChannel").checked = st.EnableFilmChannel === true;
                    page.querySelector("#txtTmdbApiKey").value = st.TmdbApiKey || "";
                    page.querySelector("#chkDexterRequireVpn").checked = st.DexterRequireVpn !== false;
                    renderDynamicProviders(page, st.EnabledProviders || [], st.SeerrEnabledProviders || []);
                    page.querySelector("#chkEnableDexterLibrarySync").checked = st.EnableDexterLibrarySync === true;
                    page.querySelector("#txtDexterLibraryName").value = st.DexterLibraryName || "Dexter";
                    page.querySelector("#txtDexterStoragePath").value = st.DexterStoragePath || "/data/streams/dexter";
                    page.querySelector("#txtDexterSubscribedItems").value = st.DexterSubscribedItems || "";
                    page.querySelector("#chkEnableDexterTrending").checked = st.EnableDexterTrending !== false;
                    page.querySelector("#numDexterTrendingLimit").value = st.DexterTrendingLimit !== undefined ? st.DexterTrendingLimit : 25;
                    page.querySelector("#chkDexterSyncMovies").checked = st.DexterSyncMovies !== false;
                    page.querySelector("#chkDexterSyncTv").checked = st.DexterSyncTv !== false;
                    page.querySelector("#selectFilmMaxHeight").value = String(st.FilmMaxHeight || 0);
                    page.querySelector("#chkFilmPreferH264").checked = st.FilmPreferH264 !== false;
                    page.querySelector("#chkEnableMusicChannel").checked = st.EnableMusicChannel === true;
                    page.querySelector("#chkEnableMonochrome").checked = st.EnableMonochrome === true;
                    page.querySelector("#chkEnableDeezer").checked = st.EnableDeezer === true;
                    page.querySelector("#chkMusicPrefetch").checked = st.MusicPrefetch !== false;
                    page.querySelector("#numMusicCacheMb").value = st.MusicCacheMb !== undefined ? st.MusicCacheMb : 4096;
                    page.querySelector("#txtMusicLibraryFolder").value = st.MusicLibraryFolder || "";
                    page.querySelector("#txtLastFmApiKey").value = st.LastFmApiKey || "";
                    page.querySelector("#chkEnablePlaylistImport").checked = st.EnablePlaylistImport === true;
                    page.querySelector("#chkImportSpotifyLinks").checked = st.ImportSpotifyLinks === true;
                    page.querySelector("#chkEnableSubsonic").checked = st.EnableSubsonic === true;
                    page.querySelector("#chkSubsonicPreferLossless").checked = st.SubsonicPreferLossless !== false;

                    // AI Recommendations (OmniRoute)
                    page.querySelector("#chkEnableAiRecommendations").checked = config.EnableAiRecommendations !== false;
                    page.querySelector("#chkRecIncludeTrendingContext").checked = config.RecommendationIncludeTrendingContext !== false;
                    page.querySelector("#txtOmniRouteBaseUrl").value = config.OmniRouteBaseUrl || "http://omniroute:20128/v1";
                    page.querySelector("#txtOmniRouteApiKey").value = config.OmniRouteApiKey || "";
                    page.querySelector("#txtOmniRouteModel").value = config.OmniRouteModel || "gemini-assistant-cascade";
                    page.querySelector("#txtRecDefaultCount").value = config.RecommendationDefaultCount || 8;
                    page.querySelector("#txtRecDefaultMinEpisodes").value = config.RecommendationDefaultMinEpisodes || 24;
                    page.querySelector("#selectRecDefaultLanguage").value = config.RecommendationDefaultLanguage || "en_dub";
                    page.querySelector("#txtRecExcludedLibraries").value = config.RecommendationExcludedLibraries || "Emby,YouTube,TV-Mediathek,Live TV,Bücher,Sammlungen";
                    page.querySelector("#txtRecIncludedLibraries").value = config.RecommendationIncludedLibraries || "";
                    page.querySelector("#txtRecDedupLibraries").value = config.RecommendationDedupLibraries || "Emby,AnimeKai,Serien,Filme";
                    page.querySelector("#selectRecDefaultMediaType").value = config.RecommendationDefaultMediaType || "mix_all";
                    page.querySelector("#chkRecIncludeTmdbSimilar").checked = config.RecommendationIncludeTmdbSimilar !== false;
                    page.querySelector("#txtRecMinRating").value = config.RecommendationMinRating !== undefined ? config.RecommendationMinRating : 7.0;
                    page.querySelector("#txtRecMinVoteCount").value = config.RecommendationMinVoteCount !== undefined ? config.RecommendationMinVoteCount : 100;
                    page.querySelector("#txtRecMinYear").value = config.RecommendationMinYear || 0;
                    page.querySelector("#txtRecMaxYear").value = config.RecommendationMaxYear || 0;
                    page.querySelector("#txtRecMaxRuntimeMinutes").value = config.RecommendationMaxRuntimeMinutes || 0;
                    page.querySelector("#txtRecExcludedGenres").value = config.RecommendationExcludedGenres || "";
                    page.querySelector("#txtRecExcludedLanguages").value = config.RecommendationExcludedLanguages || "";
                    if (page.querySelector("#txtRecSubscribedProviders")) page.querySelector("#txtRecSubscribedProviders").value = config.RecommendationSubscribedStreamingProviders || "";
                    if (page.querySelector("#selectRecProviderPolicy")) page.querySelector("#selectRecProviderPolicy").value = config.RecommendationStreamingProviderPolicy || "badge_only";
                    if (page.querySelector("#txtRecSeriesRatioPct")) page.querySelector("#txtRecSeriesRatioPct").value = config.RecommendationSeriesRatioPct !== undefined ? config.RecommendationSeriesRatioPct : -1;
                    if (page.querySelector("#txtRecAnimeRatioPct")) page.querySelector("#txtRecAnimeRatioPct").value = config.RecommendationAnimeRatioPct !== undefined ? config.RecommendationAnimeRatioPct : -1;
                    if (page.querySelector("#txtRecExcludedTags")) page.querySelector("#txtRecExcludedTags").value = config.RecommendationExcludedTags || "";
                    if (page.querySelector("#chkRecExcludeInProgress")) page.querySelector("#chkRecExcludeInProgress").checked = config.RecommendationExcludeInProgress !== false;
                    if (page.querySelector("#chkRecExcludeSyncExclusions")) page.querySelector("#chkRecExcludeSyncExclusions").checked = config.RecommendationExcludeSyncExclusions !== false;
                    if (page.querySelector("#chkRecEnableEarlyDropPenalty")) page.querySelector("#chkRecEnableEarlyDropPenalty").checked = config.RecommendationEnableEarlyDropPenalty !== false;
                    page.querySelector("#chkEnableAutoRecommendProvisioning").checked = config.EnableAutoRecommendProvisioning === true;
                    page.querySelector("#chkAutoRecommendDryRun").checked = config.AutoRecommendDryRun === true;
                    page.querySelector("#selectAutoRecommendDeliveryMode").value = config.AutoRecommendDeliveryMode || "auto";
                    page.querySelector("#txtAutoRecommendCount").value = config.AutoRecommendCount || 5;
                    page.querySelector("#txtAutoRecommendIntervalHours").value = config.AutoRecommendIntervalHours || 24;
                    page.querySelector("#txtAutoRecommendTargetUserIds").value = config.AutoRecommendTargetUserIds || config.AutoRecommendTargetUserId || "";
                    page.querySelector("#txtAutoRecommendTargetUserId").value = config.AutoRecommendTargetUserId || "";
                    page.querySelector("#txtRecCount").value = config.RecommendationDefaultCount || 8;
                    page.querySelector("#txtRecMinEpisodes").value = config.RecommendationDefaultMinEpisodes || 24;
                    page.querySelector("#selectRecAudio").value = config.RecommendationDefaultLanguage || "en_dub";
                    page.querySelector("#selectRecMediaType").value = config.RecommendationDefaultMediaType || "mix_all";

                    page.querySelector("#chkEnableNewsletter").checked = config.EnableNewsletter === true;
                    page.querySelector("#selectNewsletterTransport").value = config.NewsletterEmailTransport || "auto";
                    page.querySelector("#txtNewsletterRecipients").value = config.NewsletterRecipients || "";
                    page.querySelector("#txtNewsletterSenderEmail").value = config.NewsletterSenderEmail || "Jellyfin <noreply@example.com>";
                    page.querySelector("#txtNewsletterJellyfinUrl").value = config.NewsletterJellyfinUrl || "";
                    page.querySelector("#txtNewsletterObservedDays").value = config.NewsletterObservedDays || 7;
                    page.querySelector("#txtNewsletterMaxItems").value = config.NewsletterMaxDisplayedItems || 12;
                    page.querySelector("#chkNewsletterExcludeAnime").checked = config.NewsletterExcludeAnime !== false;
                    page.querySelector("#chkNewsletterExcludeYouTube").checked = config.NewsletterExcludeYouTube !== false;
                    if (page.querySelector("#txtNewsletterIncludedLibraries")) page.querySelector("#txtNewsletterIncludedLibraries").value = config.NewsletterIncludedLibraries || "";
                    page.querySelector("#txtNewsletterExcludedLibraries").value = config.NewsletterExcludedLibraries || "YouTube,TV-Mediathek,Mediathek,Bücher und Mangas";
                    if (page.querySelector("#txtNewsletterIncludedSources")) page.querySelector("#txtNewsletterIncludedSources").value = config.NewsletterIncludedSources || "";
                    if (page.querySelector("#txtNewsletterExcludedSources")) page.querySelector("#txtNewsletterExcludedSources").value = config.NewsletterExcludedSources || "";
                    page.querySelector("#txtNewsletterExcludedPaths").value = config.NewsletterExcludedPaths || "";
                    page.querySelector("#txtNewsletterExcludedGenres").value = config.NewsletterExcludedGenres || "Anime";
                    if (page.querySelector("#txtNewsletterExcludedUsers")) page.querySelector("#txtNewsletterExcludedUsers").value = config.NewsletterExcludedUsers || "";
                    if (page.querySelector("#txtNewsletterAnimeOptOutUsers")) page.querySelector("#txtNewsletterAnimeOptOutUsers").value = config.NewsletterAnimeOptOutUsers || "";
                    if (page.querySelector("#txtNewsletterMinReleaseYear")) page.querySelector("#txtNewsletterMinReleaseYear").value = config.NewsletterMinReleaseYear || 0;
                    page.querySelector("#txtNewsletterSmtpHost").value = config.NewsletterSmtpHost || "mail-relay";
                    page.querySelector("#txtNewsletterSmtpPort").value = config.NewsletterSmtpPort || 1025;
                    page.querySelector("#chkNewsletterSmtpSsl").checked = config.NewsletterSmtpUseSsl === true;
                    page.querySelector("#txtNewsletterSmtpUser").value = config.NewsletterSmtpUser || "";
                    page.querySelector("#txtNewsletterSmtpPass").value = config.NewsletterSmtpPass || "";
                    page.querySelector("#txtNewsletterGraphTenantId").value = config.NewsletterGraphTenantId || "";
                    page.querySelector("#txtNewsletterGraphClientId").value = config.NewsletterGraphClientId || "";
                    page.querySelector("#txtNewsletterGraphClientSecret").value = config.NewsletterGraphClientSecret || "";
                    page.querySelector("#txtNewsletterGraphSenderUpn").value = config.NewsletterGraphSenderUpn || "";
                    page.querySelector("#txtNewsletterEmailTitle").value = config.NewsletterEmailTitle || "Media Highlights";
                    page.querySelector("#selectNewsletterLanguage").value = config.NewsletterLanguage || "en";
                    page.querySelector("#txtNewsletterExcludedTitles").value = config.NewsletterExcludedTitles || "";
                    page.querySelector("#selectNewsletterHighlightSortMode").value = config.NewsletterHighlightSortMode || "rating_newest";
                    page.querySelector("#txtNewsletterEmailSubject").value = config.NewsletterEmailSubject || "{{Title}} · {{PeriodEnd}}";
                    page.querySelector("#txtNewsletterEmailSubtitle").value = config.NewsletterEmailSubtitle || "New additions from {{PeriodStart}} to {{PeriodEnd}}";
                    page.querySelector("#txtNewsletterCtaLabel").value = config.NewsletterCtaLabel || "Discover now";
                    page.querySelector("#txtNewsletterSeerrUrl").value = config.NewsletterSeerrUrl || "";
                    page.querySelector("#txtNewsletterEmailFooterText").value = config.NewsletterEmailFooterText || "Automated Media Newsletter";
                    page.querySelector("#txtNewsletterCustomHtmlTemplate").value = config.NewsletterCustomHtmlTemplate || "";
                    page.querySelector("#chkNewsletterEnableAiPersonalization").checked = config.NewsletterEnableAiPersonalization === true;
                    page.querySelector("#chkNewsletterAiSortByMatch").checked = config.NewsletterAiSortByMatch !== false;
                    page.querySelector("#chkNewsletterAutoFetchSeerrRecipients").checked = config.NewsletterAutoFetchSeerrRecipients === true;
                    page.querySelector("#txtNewsletterAiModel").value = config.NewsletterAiModel || "";
                    page.querySelector("#txtNewsletterAiMaxCandidates").value = config.NewsletterAiMaxCandidates || 24;

                    toggleSection("chkEnableRezero", "sectionRezeroSettings");
                    toggleSection("chkEnableOnePace", "sectionOnePaceSettings");
                    toggleSection("chkEnableNarutoKai", "sectionNarutoKaiSettings");
                    toggleSection("chkEnableBleachKai", "sectionBleachKaiSettings");
                    toggleSection("chkEnableConsumet", "sectionConsumetSettings");
                    updateRezeroModeVisibility(config.IntegrationMode || "SpecialSeason");

                    var med = config.Mediathek || {};
                    page.querySelector("#chkEnableMediathek").checked = med.EnableMediathek === true;
                    page.querySelector("#selectMediathekSyncMode").value = med.MediathekSyncMode || "Stream";
                    page.querySelector("#chkMediathekAutoRegister").checked = med.AutoRegisterMediathekLibraryPath !== false;
                    page.querySelector("#txtMediathekShowPath").value = (med.Paths && med.Paths.DefaultSubscriptionShowPath) || "/data/mediathek/tv";
                    page.querySelector("#txtMediathekMoviePath").value = (med.Paths && med.Paths.DefaultSubscriptionMoviePath) || "/data/mediathek/movies";
                    page.querySelector("#selectStorageBackend").value = config.StorageBackend || "Auto";
                    page.querySelector("#txtPostgresConnectionString").value = config.PostgresConnectionString || "";

                    var ai = config.AiSearch || {};
                    page.querySelector("#chkAiSearchEnabled").checked = ai.Enabled !== false;
                    page.querySelector("#chkAiSemanticSearchEnabled").checked = ai.SemanticSearchEnabled !== false;
                    page.querySelector("#txtAiEmbeddingEndpoint").value = ai.EmbeddingEndpointUrl || "";
                    page.querySelector("#txtAiEmbeddingModel").value = ai.EmbeddingModel || "";
                    page.querySelector("#txtAiEmbeddingApiKey").value = ai.EmbeddingApiKey || "";
                    page.querySelector("#txtAiChatEndpoint").value = ai.ChatEndpointUrl || "";
                    page.querySelector("#txtAiChatModel").value = ai.Model || "auto/fast";
                    page.querySelector("#txtAiChatApiKey").value = ai.ChatApiKey || "";
                    toggleSection("chkAiSearchEnabled", "sectionAiSearchSettings");
                    page.querySelector("#chkMediathekTrending").checked = med.EnableMediathekTrending === true;
                    page.querySelector("#txtMediathekTrendingChannels").value = med.MediathekTrendingChannels || "ARD,ZDF,ARTE.DE,3Sat";
                    page.querySelector("#txtMediathekTrendingLimit").value = med.MediathekTrendingLimit || 15;
                    page.querySelector("#chkMediathekRecommendations").checked = med.EnableMediathekRecommendations === true;
                    page.querySelector("#chkMediathekHomeSections").checked = med.EnableMediathekHomeSections === true;
                    page.querySelector("#chkMediathekSeerr").checked = med.EnableMediathekSeerrBridge === true;
                    page.querySelector("#chkMediathekNewznab").checked = med.EnableMediathekNewznab === true;
                    page.querySelector("#chkMediathekMissingEpisodes").checked = !!(med.MissingEpisodes && med.MissingEpisodes.EnableMissingEpisodesSync);
                    page.querySelector("#chkMediathekVirtualLibrary").checked = !!(med.VirtualLibrary && med.VirtualLibrary.EnableVirtualLibrary);
                    page.querySelector("#chkMediathekMerging").checked = !!(med.Merging && med.Merging.EnableInstanceMerging);
                    var subs = med.Subscriptions || [];
                    page.querySelector("#mediathekSubsSummary").innerText = "Active subscriptions: " + subs.length + (subs.length > 0 ? " (" + subs.map(function (s) { return s.Name; }).join(", ") + ")" : "");
                    toggleSection("chkEnableMediathek", "sectionMediathekSettings");

                    page.querySelector("#chkEnableMiscModule").checked = config.EnableMiscModule === true;
                    page.querySelector("#txtMiscLibraryName").value = config.MiscLibraryName || "Z-Misc";
                    page.querySelector("#txtMiscStoragePath").value = config.MiscStoragePath || "/data/z-misc";
                    page.querySelector("#txtMiscItemTag").value = config.MiscItemTag || "hidden-user";
                    page.querySelector("#txtMiscAllowedUsernames").value = config.MiscAllowedUsernames !== undefined ? config.MiscAllowedUsernames : "Fabian";
                    page.querySelector("#chkMiscTestModeMaxOneItem").checked = config.MiscTestModeMaxOneItem !== false;
                    page.querySelector("#txtMiscMaxItemsPerSubscription").value = config.MiscMaxItemsPerSubscription || 10;
                    page.querySelector("#chkEnableEporner").checked = config.EnableEporner === true;
                    page.querySelector("#chkEnableRedTube").checked = config.EnableRedTube === true;
                    page.querySelector("#chkEnablePornhub").checked = config.EnablePornhub === true;
                    page.querySelector("#chkEnableHentai").checked = config.EnableHentai === true;
                    page.querySelector("#chkMiscAdFreeFiltering").checked = config.MiscAdFreeFiltering !== false;
                    page.querySelector("#chkMiscDisguiseMetadata").checked = config.MiscDisguiseMetadata === true;
                    page.querySelector("#chkMiscSyncTopRecommendations").checked = config.MiscSyncTopRecommendations === true;
                    page.querySelector("#txtMiscTopRecommendationsLimit").value = config.MiscTopRecommendationsLimit || 10;
                    window._miscSubs = Array.isArray(config.MiscSubscriptions) ? config.MiscSubscriptions.slice() : [];
                    if (ns.renderMiscSubs) ns.renderMiscSubs(page);

                    Dashboard.hideLoadingMsg();
                }).catch(function (err) {
                    Dashboard.hideLoadingMsg();
                    console.error("Failed to load StreamHub config", err);
                });

                // Status query
                ApiClient.getJSON(ApiClient.getUrl("StreamHub/Status")).then(function (status) {
                    var statusEl = page.querySelector("#lblSyncStatus");
                    var lastSyncUtc = status.lastSyncUtc || status.LastSyncUtc;
                    var lastSync = lastSyncUtc ? new Date(lastSyncUtc).toLocaleString() : "Never";
                    var syncStatus = status.lastSyncStatus || status.LastSyncStatus || "Idle";
                    var totalEpisodes = status.totalSyncedEpisodes !== undefined ? status.totalSyncedEpisodes : (status.TotalSyncedEpisodes || 0);
                    var providersList = status.providers || status.Providers || [];
                    var activeProviders = providersList.filter(function(p) { return p.enabled || p.Enabled; }).map(function(p) { return p.displayName || p.DisplayName; }).join(", ") || "None enabled";
                    var resolvedStorage = status.storageRoot || status.StorageRoot || "Auto-detecting...";
                    var resolvedLibrary = status.resolvedTargetLibraryPath || status.ResolvedTargetLibraryPath || "/data/tv";
                    var symlinkActive = (status.isSymlinkActive || status.IsSymlinkActive) ? "Active (Offloaded to " + resolvedStorage + ")" : "Direct";

                    appendStatusRows(statusEl, [
                        ["Overall Status", syncStatus],
                        ["Active Providers", activeProviders],
                        ["Total Synced Episodes", totalEpisodes],
                        ["Physical Storage Root", resolvedStorage],
                        ["Target TV Library Root", resolvedLibrary],
                        ["Symlink Offloading", symlinkActive],
                        ["Last Sync", lastSync]
                    ]);
                }).catch(function() {
                    // Fallback to Rezero/Status
                    ApiClient.getJSON(ApiClient.getUrl("Rezero/Status")).then(function (status) {
                        var statusEl = page.querySelector("#lblSyncStatus");
                        appendStatusRows(statusEl, [
                            ["Status", status.lastSyncStatus || "Ready"],
                            ["Total Synced", status.totalSyncedEpisodes || 0],
                            ["Physical Storage", status.resolvedStoragePath || "Auto"]
                        ]);
                    }).catch(function() {});
                });
            }

            function renderDynamicProviders(page, enabledIds, seerrIds) {
                var container = page.querySelector("#dynamicProvidersContainer");
                if (!container) return;
                var enabledSet = {};
                var seerrSet = {};
                (enabledIds || []).forEach(function (id) { enabledSet[String(id).toLowerCase()] = true; });
                (seerrIds || []).forEach(function (id) { seerrSet[String(id).toLowerCase()] = true; });
                ApiClient.ajax({ type: "GET", url: ApiClient.getUrl("StreamHub/VideoSources"), dataType: "json" }).then(function (data) {
                    var groups = { Film: [], Anime: [], LiveTv: [] };
                    Object.keys(data || {}).forEach(function (k) {
                        var item = data[k];
                        if (!item || !item.Kind) return;
                        if (!groups[item.Kind]) groups[item.Kind] = [];
                        groups[item.Kind].push(item);
                    });
                    var labels = { Film: "Movies & TV (TMDB)", Anime: "Anime (AniList)", LiveTv: "Live TV / IPTV Playlists" };
                    var nodes = [];
                    ["Film", "Anime", "LiveTv"].forEach(function (kind) {
                        var list = groups[kind] || [];
                        if (!list.length) return;
                        nodes.push(h("div", { style: "margin:10px 0 6px;font-weight:600;", text: labels[kind] }));
                        var thead = h("thead", null, h("tr", { style: "text-align:left;color:var(--faserf-text-muted);" }, [
                            h("th", { text: "Provider" }),
                            h("th", { text: "VPN" }),
                            h("th", { text: "Stream" }),
                            h("th", { text: "Seerr Scan" }),
                            h("th", { text: "Test" })
                        ]));
                        var tbody = h("tbody");
                        list.forEach(function (p) {
                            var id = String(p.Id || "");
                            var isOn = enabledSet[id.toLowerCase()] || p.Enabled === true;
                            var isSeerrOn = seerrSet[id.toLowerCase()] || p.SeerrEnabled === true;
                            var vpnBadge = p.RequiresVpn
                                ? h("span", { style: "color:var(--faserf-warn);", text: "VPN Required" })
                                : h("span", { style: "color:var(--faserf-ok);", text: "Direct" });
                            var seerrCell = p.SupportsSeerrScan
                                ? h("input", { type: "checkbox", className: "chkDynProviderSeerr", "data-id": id, checked: isSeerrOn })
                                : "\u2014";
                            var testOut = h("span", { className: "dynTestOut", "data-id": id, style: "font-size:0.85em;" });
                            var testBtn = h("button", { type: "button", is: "emby-button", className: "raised btnTestDynProvider", "data-id": id, style: "padding:4px 10px;", text: "Test" });
                            testBtn.addEventListener("click", function () {
                                testOut.textContent = "Testing...";
                                ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/VideoSources/Test?source=" + encodeURIComponent(id)), dataType: "json" })
                                    .then(function (r) { testOut.textContent = r && r.Problem ? ("FAIL: " + r.Problem) : ("OK (" + (r && r.Seconds ? r.Seconds.toFixed(1) : "?") + "s)"); })
                                    .catch(function () { testOut.textContent = "Error"; });
                            });
                            tbody.appendChild(h("tr", { style: "border-top:1px solid var(--faserf-border);" }, [
                                h("td", { style: "padding:6px 4px;" }, [
                                    h("strong", { text: p.Name || "" }),
                                    h("div", { style: "color:var(--faserf-text-muted);font-size:0.85em;", text: p.Description || "" })
                                ]),
                                h("td", null, vpnBadge),
                                h("td", null, h("input", { type: "checkbox", className: "chkDynProviderStream", "data-id": id, checked: isOn })),
                                h("td", null, seerrCell),
                                h("td", null, [testBtn, " ", testOut])
                            ]));
                        });
                        nodes.push(h("table", { style: "width:100%;border-collapse:collapse;font-size:0.9em;" }, [thead, tbody]));
                    });
                    if (nodes.length) {
                        container.replaceChildren.apply(container, nodes);
                        container.setAttribute("data-loaded", "true");
                    } else {
                        container.replaceChildren(h("div", { className: "fieldDescription", text: "No providers found in catalog." }));
                    }
                }).catch(function () {
                    container.replaceChildren(h("div", { className: "fieldDescription", text: "Failed to load provider catalog." }));
                });
            }

    ns.pluginId = pluginId;
    ns.escapeHtml = escapeHtml;
    ns.safeHttpsUrl = safeHttpsUrl;
    ns.h = h;
    ns.toggleSection = toggleSection;
    ns.updateRezeroModeVisibility = updateRezeroModeVisibility;
    ns.loadConfig = loadConfig;
    ns.renderDynamicProviders = renderDynamicProviders;
})(window.StreamHubConfigPage = window.StreamHubConfigPage || {});
