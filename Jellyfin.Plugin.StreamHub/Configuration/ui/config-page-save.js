(function (ns) {
    "use strict";
    ns.bindConfigSave = function (page, pluginId) {
                page.querySelector("#animeKaiConfigForm").addEventListener("submit", function (e) {
                    e.preventDefault();
                    Dashboard.showLoadingMsg();
                    ApiClient.getPluginConfiguration(pluginId).then(function (config) {
                        // Global
                        config.OfferAllQualitiesInPlayer = page.querySelector("#chkOfferAllQualitiesInPlayer").checked;
                        if (page.querySelector("#chkDeprioritizeWatermarkedSources")) config.DeprioritizeWatermarkedSources = page.querySelector("#chkDeprioritizeWatermarkedSources").checked;
                        if (page.querySelector("#txtWatermarkedProvidersOrHosts")) config.WatermarkedProvidersOrHosts = page.querySelector("#txtWatermarkedProvidersOrHosts").value.trim();
                        config.EnableAutoSync = page.querySelector("#chkEnableAutoSync").checked;
                        config.SyncIntervalHours = parseInt(page.querySelector("#txtSyncIntervalHours").value, 10) || 12;
                        config.AutoRegisterLibraryPath = page.querySelector("#chkAutoRegisterLibraryPath").checked;
                        config.DedicatedStoragePath = page.querySelector("#txtDedicatedStoragePath").value.trim();
                        config.PublicServerUrl = page.querySelector("#txtPublicServerUrl").value.trim();
                        config.DefaultTargetLibraryPath = page.querySelector("#txtDefaultTargetLibraryPath").value.trim();

                        // Re:Zero
                        config.EnableRezero = page.querySelector("#chkEnableRezero").checked;
                        config.IntegrationMode = page.querySelector("#selectIntegrationMode").value;
                        config.TargetSeriesPath = page.querySelector("#txtTargetSeriesPath").value.trim();
                        config.StandaloneLibraryPath = page.querySelector("#txtStandaloneLibraryPath").value.trim();
                        config.SyncMode = page.querySelector("#selectSyncMode").value;
                        config.StreamFormat = page.querySelector("#selectStreamFormat").value;
                        config.PreferredLanguage = page.querySelector("#selectPreferredLanguage").value;
                        config.PreferredCaptions = page.querySelector("#selectPreferredCaptions").value;
                        config.ApiBaseUrl = page.querySelector("#txtApiBaseUrl").value.trim();

                        // One Pace
                        config.EnableOnePace = page.querySelector("#chkEnableOnePace").checked;
                        config.OnePaceIntegrationMode = page.querySelector("#selectOnePaceMode").value;
                        config.OnePaceTargetLibraryPath = page.querySelector("#txtOnePaceTargetDirectory").value.trim();
                        config.OnePacePreferredQuality = parseInt(page.querySelector("#selectOnePaceQuality").value, 10) || 1080;
                        config.OnePaceLanguage = page.querySelector("#selectOnePaceLanguage").value;
                        config.OnePacePixeldrainApiKey = page.querySelector("#txtOnePacePixeldrainApiKey").value.trim();

                        // Naruto Kai
                        config.EnableNarutoKai = page.querySelector("#chkEnableNarutoKai").checked;
                        config.NarutoKaiTargetLibraryPath = page.querySelector("#txtNarutoKaiTargetDirectory").value.trim();
                        config.NarutoKaiLanguage = page.querySelector("#selectNarutoKaiLanguage").value;

                        // Bleach Kai
                        config.EnableBleachKai = page.querySelector("#chkEnableBleachKai").checked;
                        config.BleachKaiTargetLibraryPath = page.querySelector("#txtBleachKaiTargetDirectory").value.trim();
                        config.BleachKaiLanguage = page.querySelector("#selectBleachKaiLanguage").value;

                        // Consumet
                        config.EnableConsumet = page.querySelector("#chkEnableConsumet").checked;
                        config.ConsumetIntegrationMode = page.querySelector("#selectConsumetIntegrationMode").value;
                        config.ConsumetApiUrl = page.querySelector("#txtConsumetApiUrl").value.trim();
                        config.ConsumetProvider = page.querySelector("#selectConsumetProvider").value;
                        config.ConsumetPreferredAudio = page.querySelector("#selectConsumetPreferredAudio").value || "sub";
                        if (page.querySelector("#txtConsumetPreferredTitleLanguage")) config.ConsumetPreferredTitleLanguage = page.querySelector("#txtConsumetPreferredTitleLanguage").value.trim() || "en";
                        config.ConsumetEnableSubtitlesByDefault = page.querySelector("#chkConsumetDefaultSubtitles").checked;
                        if (page.querySelector("#chkWriteMediaSegmentChapters")) config.WriteMediaSegmentChapters = page.querySelector("#chkWriteMediaSegmentChapters").checked;
                        if (page.querySelector("#chkExtendAnimeOutroToEof")) config.ExtendAnimeOutroToEof = page.querySelector("#chkExtendAnimeOutroToEof").checked;
                        if (page.querySelector("#txtAnimeOutroTailExtensionSeconds")) {
                            var tailExtVal = parseInt(page.querySelector("#txtAnimeOutroTailExtensionSeconds").value, 10);
                            config.AnimeOutroTailExtensionSeconds = isNaN(tailExtVal) ? 90 : Math.max(0, Math.min(300, tailExtVal));
                        }
                        if (page.querySelector("#chkTreatShortTrailingRegionsAsOutro")) config.TreatShortTrailingRegionsAsOutro = page.querySelector("#chkTreatShortTrailingRegionsAsOutro").checked;
                        if (page.querySelector("#txtShortTrailingOutroMaxSeconds")) {
                            var shortTailVal = parseInt(page.querySelector("#txtShortTrailingOutroMaxSeconds").value, 10);
                            config.ShortTrailingOutroMaxSeconds = isNaN(shortTailVal) ? 5 : Math.max(1, Math.min(30, shortTailVal));
                        }
                        config.ConsumetDynamicDirectEnabled = page.querySelector("#chkConsumetDynamicDirectEnabled").checked;
                        config.ConsumetDynamicDirectProviderMap = page.querySelector("#txtConsumetDynamicDirectProviderMap").value.trim();
                        config.ConsumetDynamicDirectFallbackToConsumet = page.querySelector("#chkConsumetDynamicDirectFallbackToConsumet").checked;
                        var dynTimeoutVal = parseInt(page.querySelector("#txtConsumetDynamicDirectTimeoutSeconds").value, 10);
                        config.ConsumetDynamicDirectTimeoutSeconds = isNaN(dynTimeoutVal) ? 12 : dynTimeoutVal;
                        config.ConsumetSubscribedShows = page.querySelector("#txtConsumetAnimeSlugs").value.trim();
                        if (page.querySelector("#chkEnableAnimeKaiGlobalGapFill")) config.EnableAnimeKaiGlobalGapFill = page.querySelector("#chkEnableAnimeKaiGlobalGapFill").checked;
                        if (page.querySelector("#chkEnableAnimeKaiSpecialsFill")) config.EnableAnimeKaiSpecialsFill = page.querySelector("#chkEnableAnimeKaiSpecialsFill").checked;
                        if (page.querySelector("#chkEnableAnimeKaiEnDubSupplement")) config.EnableAnimeKaiEnDubSupplement = page.querySelector("#chkEnableAnimeKaiEnDubSupplement").checked;
                        config.EnableConsumetTrending = page.querySelector("#chkEnableConsumetTrending").checked;
                        config.ConsumetTrendingFeed = page.querySelector("#selectConsumetTrendingFeed").value || "top-airing";
                        config.ConsumetTrendingLimit = parseInt(page.querySelector("#txtConsumetTrendingLimit").value, 10) || 10;
                        var graceVal = parseInt(page.querySelector("#txtConsumetTrendingGraceDays").value, 10);
                        config.ConsumetTrendingGraceDays = isNaN(graceVal) ? 7 : graceVal;
                        var maxTrendEpVal = parseInt(page.querySelector("#txtConsumetMaxTrendingEpisodes").value, 10);
                        config.ConsumetMaxTrendingEpisodes = isNaN(maxTrendEpVal) ? 150 : maxTrendEpVal;
                        var minYearVal = parseInt(page.querySelector("#txtConsumetMinYear").value, 10);
                        config.ConsumetMinYear = isNaN(minYearVal) ? 2012 : minYearVal;
                        config.ConsumetExcludedShows = page.querySelector("#txtConsumetExcludedShows").value.trim();
                        var maxEpVal = parseInt(page.querySelector("#txtConsumetMaxEpisodesPerSeries").value, 10);
                        config.ConsumetMaxEpisodesPerSeries = isNaN(maxEpVal) ? 0 : maxEpVal;
                        var maxSyncEpVal = parseInt(page.querySelector("#txtConsumetMaxSyncEpisodes").value, 10);
                        config.ConsumetMaxSyncEpisodes = isNaN(maxSyncEpVal) ? 0 : maxSyncEpVal;

                        // Seerr
                        config.SeerrUrl = page.querySelector("#txtSeerrUrl").value.trim();
                        config.SeerrApiKey = page.querySelector("#txtSeerrApiKey").value.trim();
                        config.EnableNotifications = page.querySelector("#chkEnableNotifications").checked;
                        config.EnableArrIndexer = page.querySelector("#chkEnableArrIndexer").checked;
                        config.ArrApiKey = page.querySelector("#txtArrApiKey").value.trim();
                        config.ArrFulfillmentMode = page.querySelector("#selectArrFulfillmentMode").value;
                        config.ArrDownloadPath = page.querySelector("#txtArrDownloadPath").value.trim();

                        // Movies & TV + Security
                        config.EnableMoviesProvider = page.querySelector("#chkEnableMoviesProvider").checked;
                        config.EnableTvProvider = page.querySelector("#chkEnableTvProvider").checked;
                        config.MovieProvidersPriority = page.querySelector("#txtMovieProvidersPriority").value.trim() || "flixhq,sflix,himovies,goku,dramacool";
                        config.MoviesStoragePath = page.querySelector("#txtMoviesStoragePath").value.trim() || "/data/streams/movies";
                        config.TvStoragePath = page.querySelector("#txtTvStoragePath").value.trim() || "/data/streams/tv";
                        config.EnableTrendingMovies = page.querySelector("#chkEnableTrendingMovies").checked;
                        config.TrendingMoviesLimit = parseInt(page.querySelector("#txtTrendingMoviesLimit").value, 10) || 10;
                        config.EnableTrendingTv = page.querySelector("#chkEnableTrendingTv").checked;
                        config.TrendingTvLimit = parseInt(page.querySelector("#txtTrendingTvLimit").value, 10) || 10;
                        config.ConsumetProxyApiKey = page.querySelector("#txtConsumetProxyApiKey").value.trim();
                        config.StreamSigningSecret = page.querySelector("#txtStreamSigningSecret").value.trim();
                        config.EnableVpn = page.querySelector("#chkEnableVpn").checked;
                        config.VpnMode = page.querySelector("#selectVpnMode").value || "Off";
                        config.VpnProxyUrl = page.querySelector("#txtVpnProxyUrl").value.trim();
                        config.VpnRouteScope = page.querySelector("#selectVpnRouteScope").value || "UncertainOnly";
                        config.VpnPreferredCountry = page.querySelector("#selectVpnPreferredCountry").value || "CH";
                        config.VpnKomodoUrl = page.querySelector("#txtVpnKomodoUrl").value.trim();
                        config.VpnKomodoStackId = page.querySelector("#txtVpnKomodoStackId").value.trim();
                        config.VpnKomodoApiKey = page.querySelector("#txtVpnKomodoApiKey").value.trim();
                        config.VpnKomodoApiSecret = page.querySelector("#txtVpnKomodoApiSecret").value.trim();

                        // CloudStream Parity & Tracker Sync
                        config.EnableCloudStreamChannel = page.querySelector("#chkEnableCloudStreamChannel").checked;
                        config.CloudStreamEnabledProviders = page.querySelector("#txtCloudStreamEnabledProviders").value.trim() || "hianime,flixhq,sflix,himovies,goku,dramacool";
                        config.EnableExtractorFallback = page.querySelector("#chkEnableExtractorFallback").checked;
                        config.CloudStreamEnabledExtractors = page.querySelector("#txtCloudStreamEnabledExtractors").value.trim();
                        config.EnableTrackerSync = page.querySelector("#chkEnableTrackerSync").checked;
                        config.TrackerAutoSubscribe = page.querySelector("#chkTrackerAutoSubscribe").checked;
                        config.AniListAccessToken = page.querySelector("#txtAniListAccessToken").value.trim();
                        config.MyAnimeListAccessToken = page.querySelector("#txtMyAnimeListAccessToken").value.trim();
                        config.SimklAccessToken = page.querySelector("#txtSimklAccessToken").value.trim();
                        config.SimklClientId = page.querySelector("#txtSimklClientId").value.trim();
                        config.EnableOnDemandDownload = page.querySelector("#chkEnableOnDemandDownload").checked;
                        config.OnDemandDownloadPath = page.querySelector("#txtOnDemandDownloadPath").value.trim();

                        // Direct Streaming Channels, Lossless Music & OpenSubsonic
                        config.Streaming = config.Streaming || {};
                        config.Streaming.EnableStreamingChannels = page.querySelector("#chkEnableStreamingChannels").checked;
                        config.Streaming.AllowedUserIds = page.querySelector("#txtStreamingAllowedUserIds").value.split(",").map(function(x) { return x.trim(); }).filter(Boolean);
                        config.Streaming.StreamingNavigationMode = page.querySelector("#selectStreamingNavMode").value || "Channels";
                        config.Streaming.EnableOnlineSearch = page.querySelector("#chkEnableOnlineSearch").checked;
                        config.Streaming.RequireVpnForUncertainProviders = page.querySelector("#chkRequireVpnForUncertainProviders").checked;
                        config.Streaming.PreferHighestQualityOnSeerrScan = page.querySelector("#chkPreferHighestQualityOnSeerrScan").checked;
                        config.Streaming.DeduplicateStreamsAcrossProviders = page.querySelector("#chkDeduplicateStreamsAcrossProviders").checked;
                        config.Streaming.LiveTvCountries = page.querySelector("#txtLiveTvCountries").value.trim() || "DE,AT,CH";
                        config.Streaming.LiveTvVavooProxyUrl = page.querySelector("#txtLiveTvVavooProxyUrl").value.trim();
                        config.Streaming.LiveTvExportPath = page.querySelector("#txtLiveTvExportPath").value.trim();
                        var dynContainer = page.querySelector("#dynamicProvidersContainer");
                        var dynCheckboxes = page.querySelectorAll(".chkDynProviderStream");
                        if (dynContainer && dynContainer.getAttribute("data-loaded") === "true" && dynCheckboxes.length > 0) {
                            var enabledProviders = [];
                            var seerrProviders = [];
                            dynCheckboxes.forEach(function(cb) { if (cb.checked) enabledProviders.push(cb.getAttribute("data-id")); });
                            page.querySelectorAll(".chkDynProviderSeerr").forEach(function(cb) { if (cb.checked) seerrProviders.push(cb.getAttribute("data-id")); });
                            config.Streaming.EnabledProviders = enabledProviders;
                            config.Streaming.SeerrEnabledProviders = seerrProviders;
                            config.Streaming.ProvidersMigrated = true;
                        }
                        config.Streaming.AnimeProviderFallback = page.querySelector("#chkAnimeProviderFallback").checked;
                        config.Streaming.PrepareNextEpisode = page.querySelector("#chkPrepareNextEpisode").checked;
                        config.Streaming.HideAdultContent = page.querySelector("#chkHideAdultContent").checked;
                        config.Streaming.HideEcchiContent = page.querySelector("#chkHideEcchiContent").checked;
                        config.Streaming.EnableFilmChannel = page.querySelector("#chkEnableFilmChannel").checked;
                        config.Streaming.TmdbApiKey = page.querySelector("#txtTmdbApiKey").value.trim();
                        config.Streaming.DexterRequireVpn = page.querySelector("#chkDexterRequireVpn").checked;
                        config.Streaming.EnableDexterLibrarySync = page.querySelector("#chkEnableDexterLibrarySync").checked;
                        config.Streaming.DexterLibraryName = page.querySelector("#txtDexterLibraryName").value.trim() || "Dexter";
                        config.Streaming.DexterStoragePath = page.querySelector("#txtDexterStoragePath").value.trim() || "/data/streams/dexter";
                        config.Streaming.DexterSubscribedItems = page.querySelector("#txtDexterSubscribedItems").value.trim();
                        config.Streaming.EnableDexterTrending = page.querySelector("#chkEnableDexterTrending").checked;
                        var dexLimit = parseInt(page.querySelector("#numDexterTrendingLimit").value, 10);
                        config.Streaming.DexterTrendingLimit = isNaN(dexLimit) ? 25 : dexLimit;
                        config.Streaming.DexterSyncMovies = page.querySelector("#chkDexterSyncMovies").checked;
                        config.Streaming.DexterSyncTv = page.querySelector("#chkDexterSyncTv").checked;
                        config.Streaming.FilmMaxHeight = parseInt(page.querySelector("#selectFilmMaxHeight").value, 10) || 0;
                        config.Streaming.FilmPreferH264 = page.querySelector("#chkFilmPreferH264").checked;
                        config.Streaming.EnableMusicChannel = page.querySelector("#chkEnableMusicChannel").checked;
                        config.Streaming.EnableMonochrome = page.querySelector("#chkEnableMonochrome").checked;
                        config.Streaming.EnableDeezer = page.querySelector("#chkEnableDeezer").checked;
                        config.Streaming.MusicPrefetch = page.querySelector("#chkMusicPrefetch").checked;
                        var mCache = parseInt(page.querySelector("#numMusicCacheMb").value, 10);
                        config.Streaming.MusicCacheMb = isNaN(mCache) ? 4096 : mCache;
                        config.Streaming.MusicLibraryFolder = page.querySelector("#txtMusicLibraryFolder").value.trim();
                        config.Streaming.LastFmApiKey = page.querySelector("#txtLastFmApiKey").value.trim();
                        config.Streaming.EnablePlaylistImport = page.querySelector("#chkEnablePlaylistImport").checked;
                        config.Streaming.ImportSpotifyLinks = page.querySelector("#chkImportSpotifyLinks").checked;
                        config.Streaming.EnableSubsonic = page.querySelector("#chkEnableSubsonic").checked;
                        config.Streaming.SubsonicPreferLossless = page.querySelector("#chkSubsonicPreferLossless").checked;

                        // AI Recommendations (OmniRoute)
                        config.EnableAiRecommendations = page.querySelector("#chkEnableAiRecommendations").checked;
                        config.RecommendationIncludeTrendingContext = page.querySelector("#chkRecIncludeTrendingContext").checked;
                        config.OmniRouteBaseUrl = page.querySelector("#txtOmniRouteBaseUrl").value.trim() || "http://omniroute:20128/v1";
                        config.OmniRouteApiKey = page.querySelector("#txtOmniRouteApiKey").value.trim();
                        config.OmniRouteModel = page.querySelector("#txtOmniRouteModel").value.trim() || "gemini-assistant-cascade";
                        config.RecommendationDefaultCount = parseInt(page.querySelector("#txtRecDefaultCount").value, 10) || 8;
                        config.RecommendationDefaultMinEpisodes = parseInt(page.querySelector("#txtRecDefaultMinEpisodes").value, 10) || 24;
                        config.RecommendationDefaultLanguage = page.querySelector("#selectRecDefaultLanguage").value || "en_dub";
                        config.RecommendationExcludedLibraries = page.querySelector("#txtRecExcludedLibraries").value.trim();
                        config.RecommendationIncludedLibraries = page.querySelector("#txtRecIncludedLibraries").value.trim();
                        config.RecommendationDedupLibraries = page.querySelector("#txtRecDedupLibraries").value.trim();
                        if (page.querySelector("#chkRecDefaultLocalOnly")) config.RecommendationDefaultLocalOnly = page.querySelector("#chkRecDefaultLocalOnly").checked;
                        if (page.querySelector("#txtRecLocalIncludedLibraries")) config.RecommendationLocalIncludedLibraries = page.querySelector("#txtRecLocalIncludedLibraries").value.trim();
                        if (page.querySelector("#txtRecLocalExcludedLibraries")) config.RecommendationLocalExcludedLibraries = page.querySelector("#txtRecLocalExcludedLibraries").value.trim();
                        config.RecommendationDefaultMediaType = page.querySelector("#selectRecDefaultMediaType").value || "mix_all";
                        config.RecommendationIncludeTmdbSimilar = page.querySelector("#chkRecIncludeTmdbSimilar").checked;
                        var minRat = parseFloat(page.querySelector("#txtRecMinRating").value);
                        config.RecommendationMinRating = isNaN(minRat) ? 7.0 : minRat;
                        var minVotes = parseInt(page.querySelector("#txtRecMinVoteCount").value, 10);
                        config.RecommendationMinVoteCount = isNaN(minVotes) ? 100 : minVotes;
                        config.RecommendationMinYear = parseInt(page.querySelector("#txtRecMinYear").value, 10) || 0;
                        config.RecommendationMaxYear = parseInt(page.querySelector("#txtRecMaxYear").value, 10) || 0;
                        config.RecommendationMaxRuntimeMinutes = parseInt(page.querySelector("#txtRecMaxRuntimeMinutes").value, 10) || 0;
                        config.RecommendationExcludedGenres = page.querySelector("#txtRecExcludedGenres").value.trim();
                        config.RecommendationExcludedLanguages = page.querySelector("#txtRecExcludedLanguages").value.trim();
                        if (page.querySelector("#txtRecSubscribedProviders")) config.RecommendationSubscribedStreamingProviders = page.querySelector("#txtRecSubscribedProviders").value.trim();
                        if (page.querySelector("#selectRecProviderPolicy")) config.RecommendationStreamingProviderPolicy = page.querySelector("#selectRecProviderPolicy").value || "badge_only";
                        if (page.querySelector("#txtRecSeriesRatioPct")) {
                            var seriesRatio = parseInt(page.querySelector("#txtRecSeriesRatioPct").value, 10);
                            config.RecommendationSeriesRatioPct = isNaN(seriesRatio) ? -1 : Math.max(-1, Math.min(100, seriesRatio));
                        }
                        if (page.querySelector("#txtRecAnimeRatioPct")) {
                            var animeRatio = parseInt(page.querySelector("#txtRecAnimeRatioPct").value, 10);
                            config.RecommendationAnimeRatioPct = isNaN(animeRatio) ? -1 : Math.max(-1, Math.min(100, animeRatio));
                        }
                        if (page.querySelector("#txtRecExcludedTags")) config.RecommendationExcludedTags = page.querySelector("#txtRecExcludedTags").value.trim();
                        if (page.querySelector("#chkRecExcludeInProgress")) config.RecommendationExcludeInProgress = page.querySelector("#chkRecExcludeInProgress").checked;
                        if (page.querySelector("#chkRecExcludeSyncExclusions")) config.RecommendationExcludeSyncExclusions = page.querySelector("#chkRecExcludeSyncExclusions").checked;
                        if (page.querySelector("#chkRecEnableEarlyDropPenalty")) config.RecommendationEnableEarlyDropPenalty = page.querySelector("#chkRecEnableEarlyDropPenalty").checked;
                        config.EnableAutoRecommendProvisioning = page.querySelector("#chkEnableAutoRecommendProvisioning").checked;
                        config.AutoRecommendDryRun = page.querySelector("#chkAutoRecommendDryRun").checked;
                        config.AutoRecommendDeliveryMode = page.querySelector("#selectAutoRecommendDeliveryMode").value || "auto";
                        config.AutoRecommendCount = parseInt(page.querySelector("#txtAutoRecommendCount").value, 10) || 5;
                        config.AutoRecommendIntervalHours = parseInt(page.querySelector("#txtAutoRecommendIntervalHours").value, 10) || 24;
                        config.AutoRecommendTargetUserIds = page.querySelector("#txtAutoRecommendTargetUserIds").value.trim();
                        config.AutoRecommendTargetUserId = config.AutoRecommendTargetUserIds;

                        config.EnableNewsletter = page.querySelector("#chkEnableNewsletter").checked;
                        config.NewsletterEmailTransport = page.querySelector("#selectNewsletterTransport").value || "auto";
                        config.NewsletterRecipients = page.querySelector("#txtNewsletterRecipients").value.trim();
                        config.NewsletterSenderEmail = page.querySelector("#txtNewsletterSenderEmail").value.trim();
                        config.NewsletterJellyfinUrl = page.querySelector("#txtNewsletterJellyfinUrl").value.trim();
                        config.NewsletterObservedDays = parseInt(page.querySelector("#txtNewsletterObservedDays").value, 10) || 7;
                        config.NewsletterMaxDisplayedItems = parseInt(page.querySelector("#txtNewsletterMaxItems").value, 10) || 12;
                        config.NewsletterExcludeAnime = page.querySelector("#chkNewsletterExcludeAnime").checked;
                        config.NewsletterExcludeYouTube = page.querySelector("#chkNewsletterExcludeYouTube").checked;
                        if (page.querySelector("#txtNewsletterIncludedLibraries")) config.NewsletterIncludedLibraries = page.querySelector("#txtNewsletterIncludedLibraries").value.trim();
                        config.NewsletterExcludedLibraries = page.querySelector("#txtNewsletterExcludedLibraries").value.trim();
                        if (page.querySelector("#txtNewsletterIncludedSources")) config.NewsletterIncludedSources = page.querySelector("#txtNewsletterIncludedSources").value.trim();
                        if (page.querySelector("#txtNewsletterExcludedSources")) config.NewsletterExcludedSources = page.querySelector("#txtNewsletterExcludedSources").value.trim();
                        config.NewsletterExcludedPaths = page.querySelector("#txtNewsletterExcludedPaths").value.trim();
                        config.NewsletterExcludedGenres = page.querySelector("#txtNewsletterExcludedGenres").value.trim();
                        if (page.querySelector("#txtNewsletterExcludedUsers")) config.NewsletterExcludedUsers = page.querySelector("#txtNewsletterExcludedUsers").value.trim();
                        if (page.querySelector("#txtNewsletterAnimeOptOutUsers")) config.NewsletterAnimeOptOutUsers = page.querySelector("#txtNewsletterAnimeOptOutUsers").value.trim();
                        if (page.querySelector("#txtNewsletterMinReleaseYear")) config.NewsletterMinReleaseYear = parseInt(page.querySelector("#txtNewsletterMinReleaseYear").value, 10) || 0;
                        config.NewsletterSmtpHost = page.querySelector("#txtNewsletterSmtpHost").value.trim() || "mail-relay";
                        config.NewsletterSmtpPort = parseInt(page.querySelector("#txtNewsletterSmtpPort").value, 10) || 1025;
                        config.NewsletterSmtpUseSsl = page.querySelector("#chkNewsletterSmtpSsl").checked;
                        config.NewsletterSmtpUser = page.querySelector("#txtNewsletterSmtpUser").value.trim();
                        config.NewsletterSmtpPass = page.querySelector("#txtNewsletterSmtpPass").value;
                        config.NewsletterGraphTenantId = page.querySelector("#txtNewsletterGraphTenantId").value.trim();
                        config.NewsletterGraphClientId = page.querySelector("#txtNewsletterGraphClientId").value.trim();
                        config.NewsletterGraphClientSecret = page.querySelector("#txtNewsletterGraphClientSecret").value;
                        config.NewsletterGraphSenderUpn = page.querySelector("#txtNewsletterGraphSenderUpn").value.trim();
                        config.NewsletterEmailTitle = page.querySelector("#txtNewsletterEmailTitle").value.trim() || "Media Highlights";
                        config.NewsletterLanguage = page.querySelector("#selectNewsletterLanguage").value || "en";
                        config.NewsletterExcludedTitles = page.querySelector("#txtNewsletterExcludedTitles").value.trim();
                        config.NewsletterHighlightSortMode = page.querySelector("#selectNewsletterHighlightSortMode").value || "rating_newest";
                        config.NewsletterEmailSubject = page.querySelector("#txtNewsletterEmailSubject").value.trim() || "{{Title}} · {{PeriodEnd}}";
                        config.NewsletterEmailSubtitle = page.querySelector("#txtNewsletterEmailSubtitle").value.trim() || "New additions from {{PeriodStart}} to {{PeriodEnd}}";
                        config.NewsletterCtaLabel = page.querySelector("#txtNewsletterCtaLabel").value.trim() || "Discover now";
                        config.NewsletterSeerrUrl = page.querySelector("#txtNewsletterSeerrUrl").value.trim();
                        config.NewsletterEmailFooterText = page.querySelector("#txtNewsletterEmailFooterText").value.trim() || "Automated Media Newsletter";
                        config.NewsletterCustomHtmlTemplate = page.querySelector("#txtNewsletterCustomHtmlTemplate").value;
                        config.NewsletterEnableAiPersonalization = page.querySelector("#chkNewsletterEnableAiPersonalization").checked;
                        config.NewsletterAiSortByMatch = page.querySelector("#chkNewsletterAiSortByMatch").checked;
                        config.NewsletterAutoFetchSeerrRecipients = page.querySelector("#chkNewsletterAutoFetchSeerrRecipients").checked;
                        config.NewsletterAiModel = page.querySelector("#txtNewsletterAiModel").value.trim();
                        config.NewsletterAiMaxCandidates = parseInt(page.querySelector("#txtNewsletterAiMaxCandidates").value, 10) || 24;

                        config.Mediathek = config.Mediathek || {};
                        config.Mediathek.EnableMediathek = page.querySelector("#chkEnableMediathek").checked;
                        config.Mediathek.MediathekSyncMode = page.querySelector("#selectMediathekSyncMode").value || "Stream";
                        config.Mediathek.AutoRegisterMediathekLibraryPath = page.querySelector("#chkMediathekAutoRegister").checked;
                        config.Mediathek.Paths = config.Mediathek.Paths || {};
                        config.Mediathek.Paths.DefaultSubscriptionShowPath = page.querySelector("#txtMediathekShowPath").value.trim() || "/data/mediathek/tv";
                        config.Mediathek.Paths.DefaultSubscriptionMoviePath = page.querySelector("#txtMediathekMoviePath").value.trim() || "/data/mediathek/movies";
                        config.Mediathek.EnableMediathekTrending = page.querySelector("#chkMediathekTrending").checked;
                        config.Mediathek.MediathekTrendingChannels = page.querySelector("#txtMediathekTrendingChannels").value.trim() || "ARD,ZDF,ARTE.DE,3Sat";
                        config.Mediathek.MediathekTrendingLimit = parseInt(page.querySelector("#txtMediathekTrendingLimit").value, 10) || 15;
                        config.Mediathek.EnableMediathekRecommendations = page.querySelector("#chkMediathekRecommendations").checked;
                        config.Mediathek.EnableMediathekHomeSections = page.querySelector("#chkMediathekHomeSections").checked;
                        config.Mediathek.EnableMediathekSeerrBridge = page.querySelector("#chkMediathekSeerr").checked;
                        config.Mediathek.EnableMediathekNewznab = page.querySelector("#chkMediathekNewznab").checked;
                        config.Mediathek.MissingEpisodes = config.Mediathek.MissingEpisodes || {};
                        config.Mediathek.MissingEpisodes.EnableMissingEpisodesSync = page.querySelector("#chkMediathekMissingEpisodes").checked;
                        config.Mediathek.VirtualLibrary = config.Mediathek.VirtualLibrary || {};
                        config.Mediathek.VirtualLibrary.EnableVirtualLibrary = page.querySelector("#chkMediathekVirtualLibrary").checked;
                        config.Mediathek.Merging = config.Mediathek.Merging || {};
                        config.Mediathek.Merging.EnableInstanceMerging = page.querySelector("#chkMediathekMerging").checked;
                        config.StorageBackend = page.querySelector("#selectStorageBackend").value || "Auto";
                        config.PostgresConnectionString = page.querySelector("#txtPostgresConnectionString").value.trim();

                        config.AiSearch = config.AiSearch || {};
                        config.AiSearch.Enabled = page.querySelector("#chkAiSearchEnabled").checked;
                        config.AiSearch.SemanticSearchEnabled = page.querySelector("#chkAiSemanticSearchEnabled").checked;
                        config.AiSearch.EmbeddingEndpointUrl = page.querySelector("#txtAiEmbeddingEndpoint").value.trim();
                        config.AiSearch.EmbeddingModel = page.querySelector("#txtAiEmbeddingModel").value.trim();
                        config.AiSearch.EmbeddingApiKey = page.querySelector("#txtAiEmbeddingApiKey").value.trim();
                        config.AiSearch.ChatEndpointUrl = page.querySelector("#txtAiChatEndpoint").value.trim();
                        config.AiSearch.Model = page.querySelector("#txtAiChatModel").value.trim() || "auto/fast";
                        config.AiSearch.ChatApiKey = page.querySelector("#txtAiChatApiKey").value.trim();

                        config.EnableMiscModule = page.querySelector("#chkEnableMiscModule").checked;
                        config.MiscLibraryName = page.querySelector("#txtMiscLibraryName").value.trim() || "Z-Misc";
                        config.MiscStoragePath = page.querySelector("#txtMiscStoragePath").value.trim() || "/data/z-misc";
                        config.MiscItemTag = page.querySelector("#txtMiscItemTag").value.trim() || "hidden-user";
                        config.MiscAllowedUsernames = page.querySelector("#txtMiscAllowedUsernames").value.trim();
                        config.MiscTestModeMaxOneItem = page.querySelector("#chkMiscTestModeMaxOneItem").checked;
                        config.MiscMaxItemsPerSubscription = parseInt(page.querySelector("#txtMiscMaxItemsPerSubscription").value, 10) || 10;
                        config.EnableEporner = page.querySelector("#chkEnableEporner").checked;
                        config.EnableRedTube = page.querySelector("#chkEnableRedTube").checked;
                        config.EnablePornhub = page.querySelector("#chkEnablePornhub").checked;
                        config.EnableHentai = page.querySelector("#chkEnableHentai").checked;
                        config.MiscAdFreeFiltering = page.querySelector("#chkMiscAdFreeFiltering").checked;
                        config.MiscDisguiseMetadata = page.querySelector("#chkMiscDisguiseMetadata").checked;
                        config.MiscSyncTopRecommendations = page.querySelector("#chkMiscSyncTopRecommendations").checked;
                        config.MiscTopRecommendationsLimit = parseInt(page.querySelector("#txtMiscTopRecommendationsLimit").value, 10) || 10;
                        config.MiscSubscriptions = window._miscSubs || [];

                        ApiClient.updatePluginConfiguration(pluginId, config).then(function (result) {
                            Dashboard.processPluginConfigurationUpdateResult(result);
                        });
                    });
                    return false;
                });
    };
})(window.StreamHubConfigPage = window.StreamHubConfigPage || {});
