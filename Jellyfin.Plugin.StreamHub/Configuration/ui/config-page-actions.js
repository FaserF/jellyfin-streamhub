(function (ns) {
    "use strict";

    var safeHttpsUrl = ns.safeHttpsUrl;
    var h = ns.h;

    function toast(message, variant) {
        var ui = window.FaserFJellyfinUI;
        if (ui && typeof ui.showToast === "function") ui.showToast(message, variant);
    }

    function confirmModal(opts) {
        var ui = window.FaserFJellyfinUI;
        return (ui && typeof ui.confirmModal === "function") ? ui.confirmModal(opts) : Promise.resolve(false);
    }

    ns.renderMiscSubs = function renderMiscSubs(page) {
        var listEl = page.querySelector("#miscSubsList");
        if (!listEl) return;
        var subs = window._miscSubs || [];
        if (subs.length === 0) {
            listEl.replaceChildren(h("div", { className: "fieldDescription", text: "No manual subscriptions configured." }));
            return;
        }
        var rows = subs.map(function (s, idx) {
            var btn = h("button", { type: "button", className: "raised btnRemoveMiscSub sh-btn-xs", "data-idx": idx, text: "Remove" });
            btn.addEventListener("click", function () {
                window._miscSubs.splice(idx, 1);
                renderMiscSubs(page);
            });
            return h("div", { className: "sh-sub-row" }, [
                h("span", null, [
                    h("b", { text: s.Provider || "Eporner" }),
                    " [" + (s.Type || "Keyword") + "]: " + (s.Query || "")
                ]),
                btn
            ]);
        });
        listEl.replaceChildren.apply(listEl, rows);
    };

    ns.bindConfigActions = function (page) {
        var toggleSection = ns.toggleSection;
        var updateRezeroModeVisibility = ns.updateRezeroModeVisibility;
        var renderMiscSubs = ns.renderMiscSubs;

        page.querySelector("#chkEnableRezero").addEventListener("change", function () { toggleSection("chkEnableRezero", "sectionRezeroSettings"); });
        page.querySelector("#chkEnableOnePace").addEventListener("change", function () { toggleSection("chkEnableOnePace", "sectionOnePaceSettings"); });
        page.querySelector("#chkEnableNarutoKai").addEventListener("change", function () { toggleSection("chkEnableNarutoKai", "sectionNarutoKaiSettings"); });
        page.querySelector("#chkEnableBleachKai").addEventListener("change", function () { toggleSection("chkEnableBleachKai", "sectionBleachKaiSettings"); });
        page.querySelector("#chkEnableConsumet").addEventListener("change", function () { toggleSection("chkEnableConsumet", "sectionConsumetSettings"); });
        page.querySelector("#chkEnableMediathek").addEventListener("change", function () { toggleSection("chkEnableMediathek", "sectionMediathekSettings"); });
        page.querySelector("#chkAiSearchEnabled").addEventListener("change", function () { toggleSection("chkAiSearchEnabled", "sectionAiSearchSettings"); });

        page.querySelector("#btnAiRebuildIndex").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("AiSearch/RebuildIndex") }).then(function () {
                Dashboard.hideLoadingMsg();
                toast("Semantic vector index rebuild triggered.", "ok");
            }).catch(function () {
                Dashboard.hideLoadingMsg();
                toast("Failed to trigger semantic index rebuild.", "error");
            });
        });

        page.querySelector("#btnMediathekSmartRequest").addEventListener("click", function () {
            var q = page.querySelector("#txtMediathekReqQuery").value.trim();
            var ch = page.querySelector("#txtMediathekReqChannel").value.trim();
            if (!q) { toast("Please enter a Mediathek show or topic query.", "error"); return; }
            Dashboard.showLoadingMsg();
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Mediathek/Request"),
                contentType: "application/json",
                data: JSON.stringify({ Name: q, Query: q, Channel: ch || null })
            }).then(function () {
                Dashboard.hideLoadingMsg();
                page.querySelector("#txtMediathekReqQuery").value = "";
                toast("Mediathek subscription queued: " + q, "ok");
                ns.loadConfig(page);
            }).catch(function () {
                Dashboard.hideLoadingMsg();
                toast("Failed to queue Mediathek request.", "error");
            });
        });

        page.querySelector("#selectIntegrationMode").addEventListener("change", function () {
            updateRezeroModeVisibility(this.value);
        });

        page.querySelector("#btnAddMiscSub").addEventListener("click", function () {
            var q = page.querySelector("#txtMiscSubQuery").value.trim();
            if (!q) { toast("Please enter a keyword, creator, or URL.", "error"); return; }
            window._miscSubs = window._miscSubs || [];
            window._miscSubs.push({
                Id: (Date.now().toString(36) + Math.random().toString(36).slice(2)),
                Provider: page.querySelector("#selMiscSubProvider").value || "Eporner",
                Type: page.querySelector("#selMiscSubType").value || "Keyword",
                Query: q,
                Label: q,
                Enabled: true
            });
            page.querySelector("#txtMiscSubQuery").value = "";
            renderMiscSubs(page);
        });

        page.querySelector("#btnMiscEnforceIsolation").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/Misc/EnforceIsolation") }).then(function (res) {
                Dashboard.hideLoadingMsg();
                var data = typeof res === "string" ? JSON.parse(res) : res;
                toast(data.enforced ? "User isolation enforced." : "Misc module is disabled.", data.enforced ? "ok" : "");
            }).catch(function () {
                Dashboard.hideLoadingMsg();
                toast("Failed to enforce user isolation.", "error");
            });
        });

        page.querySelector("#btnMiscSyncNow").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/Misc/Sync") }).then(function (res) {
                Dashboard.hideLoadingMsg();
                var data = typeof res === "string" ? JSON.parse(res) : res;
                toast("Misc sync completed: " + (data.synced || 0) + " item(s) synced.", "ok");
            }).catch(function () {
                Dashboard.hideLoadingMsg();
                toast("Misc sync failed.", "error");
            });
        });

        page.querySelector("#btnVpnTestWake").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/Vpn/Start") }).then(function (res) {
                Dashboard.hideLoadingMsg();
                var data = typeof res === "string" ? JSON.parse(res) : res;
                var st = data.Status || data.status || {};
                var c = st.ConsumetProxyStatus || st.consumetProxyStatus || {};
                page.querySelector("#vpnStatusBadge").replaceChildren(
                    "Started: ", h("b", { text: String(data.Started || data.started) }),
                    " | Proxy: ", h("b", { text: String(st.ProxyReachable || st.proxyReachable) }),
                    " | Exit IP: ", h("code", { text: c.exitIp || "-" })
                );
            }).catch(function (err) {
                Dashboard.hideLoadingMsg();
                page.querySelector("#vpnStatusBadge").textContent = "Error: " + ((err && err.message) || JSON.stringify(err));
            });
        });

        page.querySelector("#btnManualSync").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/Sync") }).then(function (res) {
                Dashboard.hideLoadingMsg();
                var data = typeof res === "string" ? JSON.parse(res) : res;
                toast((data && data.message) ? data.message : "Synchronization finished.", "ok");
                ns.loadConfig(page);
            }).catch(function (err) {
                Dashboard.hideLoadingMsg();
                toast("Sync failed: " + ((err && err.message) || JSON.stringify(err)), "error");
            });
        });

        var latestPlanId = null;
        function renderMigrationReport(report) {
            latestPlanId = report && report.PlanId ? report.PlanId : null;
            var s = report.Summary || {};
            var gb = ((s.TotalReclaimableBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
            page.querySelector("#migrationSummary").replaceChildren(
                "Plan: ", h("code", { text: latestPlanId || "-" }),
                " | Anime: ", h("b", { text: s.TotalAnimeTitles || 0 }),
                " | Eligible: ", h("b", { text: s.EligibleItems || 0 }),
                " | Warnings: ", h("b", { className: "sh-warn-text", text: s.WarnedItems || 0 }),
                " | Not Found: ", h("b", { text: s.NotFoundItems || 0 }),
                " | Reclaimable: ", h("b", { text: gb + " GB" })
            );
            var thead = h("thead", null, h("tr", null, ["Title", "Type", "Eligible", "Warn", "GB", "Override Warnings"].map(function (t) { return h("th", { text: t }); })));
            var tbody = h("tbody");
            (report.Titles || []).forEach(function (t) {
                var tGb = ((t.ReclaimableBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
                var titleCell = h("td", null, [t.Title || "", (t.Warnings && t.Warnings.length) ? h("div", { className: "sh-warn-note", text: t.Warnings.join("; ") }) : null]);
                var chkCell = h("td", null, (t.WarnedCount > 0) ? [h("input", { type: "checkbox", className: "chkMigrationOverride", "data-key": t.Key || "", "aria-label": "Force override warnings for " + (t.Title || "") }), " Force"] : "-");
                tbody.appendChild(h("tr", null, [titleCell, h("td", { text: t.MediaType || "" }), h("td", { text: t.EligibleCount }), h("td", { text: t.WarnedCount }), h("td", { text: tGb }), chkCell]));
            });
            page.querySelector("#migrationResults").replaceChildren(h("table", { className: "sh-mig-table" }, [thead, tbody]));
            page.querySelector("#btnMigrationExecute").disabled = !latestPlanId || ((s.EligibleItems || 0) === 0 && (s.WarnedItems || 0) === 0);
        }

        page.querySelector("#btnMigrationDryRun").addEventListener("click", function () {
            Dashboard.showLoadingMsg();
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Migration/DryRun"),
                contentType: "application/json",
                data: JSON.stringify({ SourceRoot: page.querySelector("#txtMigrationSourceRoot").value.trim() || "/data/cloud_pool", IncludeSeries: true, IncludeMovies: true })
            }).then(function (res) {
                Dashboard.hideLoadingMsg();
                renderMigrationReport(typeof res === "string" ? JSON.parse(res) : res);
            }).catch(function (err) {
                Dashboard.hideLoadingMsg();
                toast("Dry-Run failed: " + ((err && err.message) || JSON.stringify(err)), "error");
            });
        });

        page.querySelector("#btnMigrationExecute").addEventListener("click", function () {
            if (!latestPlanId) return;
            var overrides = Array.prototype.slice.call(page.querySelectorAll(".chkMigrationOverride:checked")).map(function (el) { return el.getAttribute("data-key"); });
            confirmModal({
                title: "Execute Migration",
                message: "Execute migration for Plan " + latestPlanId + "? Verified .strm files will be created and eligible source files will be permanently deleted.",
                confirmLabel: "Execute & Delete",
                cancelLabel: "Cancel",
                danger: true
            }).then(function (confirmed) {
                if (!confirmed) return;
                Dashboard.showLoadingMsg();
                ApiClient.ajax({
                    type: "POST",
                    url: ApiClient.getUrl("StreamHub/Migration/Execute"),
                    contentType: "application/json",
                    data: JSON.stringify({ PlanId: latestPlanId, ConfirmDelete: true, OverrideKeys: overrides })
                }).then(function (res) {
                    Dashboard.hideLoadingMsg();
                    var data = typeof res === "string" ? JSON.parse(res) : res;
                    renderMigrationReport(data);
                    var freed = (((data.Summary || {}).FreedBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
                    toast("Migration complete. Freed " + freed + " GB.", "ok");
                }).catch(function (err) {
                    Dashboard.hideLoadingMsg();
                    toast("Migration failed: " + ((err && err.message) || JSON.stringify(err)), "error");
                });
            });
        });

        var recUsersCache = [];
        function renderRecLibraries(userId) {
            var container = page.querySelector("#recLibrariesContainer");
            var user = recUsersCache.find(function (u) { return (u.Id || u.id) === userId; });
            var libs = user ? (user.Libraries || user.libraries || []) : [];
            container.replaceChildren.apply(container, libs.map(function (lib) {
                return h("label", { className: "sh-rec-lib" }, [
                    h("input", { type: "checkbox", className: "chkRecLib", value: lib.Id || lib.id || "", checked: Boolean(lib.SelectedByDefault || lib.selectedByDefault) }),
                    " " + (lib.Name || lib.name || "")
                ]);
            }));
        }

        function loadRecDismissals(userId) {
            if (!userId) return;
            ApiClient.getJSON(ApiClient.getUrl("StreamHub/Recommendations/Preferences", { userId: userId })).then(function (p) {
                if (page.querySelector("#chkUserPreferLongerSeries")) page.querySelector("#chkUserPreferLongerSeries").checked = Boolean(p && (p.PreferLongerSeries || p.preferLongerSeries));
                if (page.querySelector("#txtUserPreferredMinEpisodes")) page.querySelector("#txtUserPreferredMinEpisodes").value = (p && (p.PreferredMinEpisodes || p.preferredMinEpisodes)) || 13;
            }).catch(function () { /* ignore unavailable prefs */ });
            ApiClient.getJSON(ApiClient.getUrl("StreamHub/Recommendations/Dismissals", { userId: userId })).then(function (items) {
                items = items || [];
                page.querySelector("#recDismissedCount").textContent = items.length;
                var listEl = page.querySelector("#recDismissedList");
                listEl.replaceChildren.apply(listEl, items.map(function (d) {
                    var title = d.Title || d.title || "";
                    var reason = d.Reason || d.reason || "already_seen";
                    var btn = h("button", { type: "button", className: "btnUndoDismiss sh-dismiss-undo", "aria-label": "Undo dismiss " + title, "data-title": title, text: "\u00D7" });
                    btn.addEventListener("click", function (ev) {
                        ev.preventDefault();
                        ApiClient.ajax({ type: "DELETE", url: ApiClient.getUrl("StreamHub/Recommendations/Dismiss", { userId: userId, title: title }) }).then(function () {
                            loadRecDismissals(userId);
                        });
                    });
                    return h("span", { className: "sh-dismiss-chip" }, [title + " (" + reason + ") ", btn]);
                }));
            }).catch(function () { /* ignore unavailable dismissals */ });
        }

        ApiClient.getJSON(ApiClient.getUrl("StreamHub/Recommendations/Users")).then(function (users) {
            recUsersCache = users || [];
            var sel = page.querySelector("#selectRecUser");
            sel.replaceChildren.apply(sel, recUsersCache.map(function (u) {
                return h("option", { value: u.Id || u.id || "", text: u.Name || u.name || "" });
            }));
            if (recUsersCache.length > 0) {
                var firstId = recUsersCache[0].Id || recUsersCache[0].id;
                renderRecLibraries(firstId);
                loadRecDismissals(firstId);
            }
        }).catch(function () { /* ignore unavailable users */ });

        page.querySelector("#selectRecUser").addEventListener("change", function () {
            renderRecLibraries(this.value);
            loadRecDismissals(this.value);
        });
        var btnSavePrefs = page.querySelector("#btnSaveUserRecPrefs");
        if (btnSavePrefs) btnSavePrefs.addEventListener("click", function () {
            var uid = page.querySelector("#selectRecUser").value; if (!uid) return;
            var payload = { UserId: uid, PreferLongerSeries: Boolean(page.querySelector("#chkUserPreferLongerSeries").checked), PreferredMinEpisodes: parseInt(page.querySelector("#txtUserPreferredMinEpisodes").value, 10) || 13 };
            ApiClient.ajax({ type: "PUT", url: ApiClient.getUrl("StreamHub/Recommendations/Preferences"), contentType: "application/json", data: JSON.stringify(payload) })
                .then(function () { toast("User preference saved.", "ok"); })
                .catch(function () { toast("Failed to save user preference.", "error"); });
        });

        page.querySelector("#btnGenerateRecommendations").addEventListener("click", function () {
            var userId = page.querySelector("#selectRecUser").value;
            if (!userId) { toast("Please select a Jellyfin user.", "error"); return; }
            var libIds = Array.prototype.slice.call(page.querySelectorAll(".chkRecLib:checked")).map(function (el) { return el.value; });
            var payload = {
                UserId: userId,
                Count: parseInt(page.querySelector("#txtRecCount").value, 10) || 8,
                MediaType: page.querySelector("#selectRecMediaType").value || "mix",
                MinEpisodes: parseInt(page.querySelector("#txtRecMinEpisodes").value, 10) || 24,
                AudioPreference: page.querySelector("#selectRecAudio").value || "en_dub",
                MoodPrompt: page.querySelector("#txtRecMoodPrompt").value.trim() || null,
                LibraryIds: libIds
            };
            page.querySelector("#recStatusText").innerText = "Generating via OmniRoute...";
            Dashboard.showLoadingMsg();
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Recommendations/Generate"),
                contentType: "application/json",
                data: JSON.stringify(payload)
            }).then(function (res) {
                Dashboard.hideLoadingMsg();
                var data = typeof res === "string" ? JSON.parse(res) : res;
                var items = data.Items || data.items || [];
                page.querySelector("#recStatusText").textContent = items.length + " recommendations (" + (data.ModelUsed || data.modelUsed || "") + ")";
                var grid = page.querySelector("#recResultsGrid");
                var cards = items.map(function (it, idx) {
                    var title = it.Title || it.title || "";
                    var year = it.Year || it.year || "";
                    var eps = it.EpisodeCount || it.episodeCount;
                    var audio = it.AudioInfo || it.audioInfo || "";
                    var reason = it.Reason || it.reason || "";
                    var poster = safeHttpsUrl(it.PosterUrl || it.posterUrl || "");
                    var rating = it.Rating || it.rating;
                    var tmdbId = it.TmdbId || it.tmdbId || "";
                    var slug = it.Slug || it.slug || "";
                    var mediaType = it.MediaType || it.mediaType || "series";
                    var meta = mediaType + (eps ? " \u2022 " + eps + " eps" : "") + (rating ? " \u2022 \u2605 " + Number(rating).toFixed(1) : "");
                    var reqBtn = h("button", { type: "button", className: "raised button-submit btnRecRequest sh-rec-btn", "data-title": title, "data-slug": slug, "data-tmdb": tmdbId, "data-type": mediaType, text: "Request" });
                    var disBtn = h("button", { type: "button", className: "raised btnRecDismiss sh-rec-btn", "data-title": title, text: "Already Seen / Dismiss" });
                    var safePoster = safeHttpsUrl(poster);
                    var card = h("div", { className: "recCard sh-rec-card", "data-idx": idx }, [
                        h("div", { className: "sh-rec-card-head" }, [
                            safePoster ? h("img", { src: safePoster, alt: title, className: "sh-rec-poster" }) : null,
                            h("div", { className: "sh-rec-body" }, [
                                h("div", { className: "sh-rec-title", text: title + (year ? " (" + year + ")" : "") }),
                                h("div", { className: "sh-rec-meta", text: meta }),
                                audio ? h("div", { className: "sh-rec-audio", text: audio }) : null
                            ])
                        ]),
                        h("div", { className: "sh-rec-reason", text: reason }),
                        h("div", { className: "sh-rec-actions" }, [reqBtn, disBtn])
                    ]);
                    reqBtn.addEventListener("click", function () {
                        reqBtn.disabled = true;
                        reqBtn.textContent = "Requesting...";
                        ApiClient.ajax({
                            type: "POST",
                            url: ApiClient.getUrl("StreamHub/Recommendations/Request"),
                            contentType: "application/json",
                            data: JSON.stringify({
                                UserId: userId,
                                Title: title,
                                Slug: slug || null,
                                TmdbId: tmdbId ? parseInt(tmdbId, 10) : null,
                                MediaType: mediaType || "series"
                            })
                        }).then(function () {
                            reqBtn.textContent = "Requested";
                        }).catch(function () {
                            reqBtn.disabled = false;
                            reqBtn.textContent = "Retry Request";
                        });
                    });
                    disBtn.addEventListener("click", function () {
                        ApiClient.ajax({
                            type: "POST",
                            url: ApiClient.getUrl("StreamHub/Recommendations/Dismiss"),
                            contentType: "application/json",
                            data: JSON.stringify({ UserId: userId, Title: title, Reason: "already_seen" })
                        }).then(function () {
                            card.remove();
                            loadRecDismissals(userId);
                        });
                    });
                    return card;
                });
                grid.replaceChildren.apply(grid, cards);
            }).catch(function (err) {
                Dashboard.hideLoadingMsg();
                page.querySelector("#recStatusText").textContent = "Failed: " + ((err && err.message) || "Check OmniRoute config");
            });
        });

        function runStreamingAction(method, endpoint, label) {
            var statusEl = page.querySelector("#streamingActionStatus");
            statusEl.innerText = label + "...";
            ApiClient.ajax({ type: method, url: ApiClient.getUrl(endpoint) }).then(function () {
                statusEl.innerText = label + " completed.";
            }).catch(function (err) {
                statusEl.innerText = label + " failed: " + ((err && err.message) || "error");
            });
        }
        page.querySelector("#btnWarmCatalogCache").addEventListener("click", function () { runStreamingAction("POST", "StreamHub/Cache/Warm", "Catalog cache warm-up"); });
        page.querySelector("#btnClearCatalogCache").addEventListener("click", function () { runStreamingAction("POST", "StreamHub/Cache/Clear", "Catalog cache clear"); });
        page.querySelector("#btnClearSearchHistory").addEventListener("click", function () { runStreamingAction("POST", "StreamHub/SearchResults/Clear", "Search history clear"); });

        function runDirectMigration(dryRun) {
            var statusEl = page.querySelector("#streamingActionStatus");
            statusEl.innerText = (dryRun ? "Auditing" : "Converting") + " Consumet .strm files...";
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Migration/ConsumetToDirect?dryRun=" + (dryRun ? "true" : "false")),
                dataType: "json"
            }).then(function (rep) {
                statusEl.innerText = "Scanned: " + rep.ScannedConsumetFiles + ", " + (dryRun ? "Eligible: " : "Converted: ") + rep.ConvertedFiles + ", Kept on Consumet: " + rep.KeptConsumetFiles;
            }).catch(function (err) {
                statusEl.innerText = "Migration failed: " + ((err && err.message) || "error");
            });
        }
        page.querySelector("#btnMigrateConsumetDirectDry").addEventListener("click", function () { runDirectMigration(true); });
        page.querySelector("#btnMigrateConsumetDirectExec").addEventListener("click", function () { runDirectMigration(false); });

        function buildNewsletterTestQuery(includeRecipient) {
            var params = [];
            if (includeRecipient) {
                var rec = page.querySelector("#txtNewsletterTestRecipient").value.trim(), uidEl = page.querySelector("#txtNewsletterTestUserId");
                if (rec) params.push("recipient=" + encodeURIComponent(rec));
                if (uidEl && uidEl.value.trim()) params.push("userId=" + encodeURIComponent(uidEl.value.trim()));
            }
            var sinceDate = page.querySelector("#txtNewsletterTestSinceDate").value.trim(), days = page.querySelector("#txtNewsletterTestDays").value.trim();
            if (sinceDate) params.push("sinceDate=" + encodeURIComponent(sinceDate));
            if (days) params.push("days=" + encodeURIComponent(days));
            return params.length ? "?" + params.join("&") : "";
        }
        var btnLoadNlUsers = page.querySelector("#btnLoadNewsletterUsers");
        if (btnLoadNlUsers) {
            btnLoadNlUsers.addEventListener("click", function () {
                var status = page.querySelector("#newsletterUsersStatus"), container = page.querySelector("#newsletterUsersTable");
                status.textContent = "Loading users...";
                ApiClient.ajax({ type: "GET", url: ApiClient.getUrl("StreamHub/Newsletter/Admin/UserPreferences"), dataType: "json" }).then(function (rows) {
                    status.textContent = rows.length + " user(s) loaded.";
                    var thead = h("thead", null, h("tr", null, [
                        h("th", { style: "text-align:left;padding:6px;", text: "User" }), h("th", { text: "Enabled" }),
                        h("th", { text: "Include Watched/In-Progress" }), h("th", { text: "Scope" }), h("th", { text: "Save" })
                    ]));
                    var tbody = h("tbody");
                    rows.forEach(function (r) {
                        var chkEn = h("input", { type: "checkbox", className: "nl-u-en", checked: r.enabled !== false });
                        var chkW = h("input", { type: "checkbox", className: "nl-u-watched", checked: Boolean(r.includeWatchedOrInProgress) });
                        var selScope = h("select", { className: "nl-u-scope" }, [
                            h("option", { value: "all", selected: r.contentScope === "all", text: "All" }),
                            h("option", { value: "movies", selected: r.contentScope === "movies", text: "Movies" }),
                            h("option", { value: "series", selected: r.contentScope === "series", text: "Series" })
                        ]);
                        var saveBtn = h("button", { type: "button", className: "raised nl-u-save", text: "Save" });
                        saveBtn.addEventListener("click", function () {
                            var payload = { enabled: chkEn.checked, includeWatchedOrInProgress: chkW.checked, includeAnime: r.includeAnime, contentScope: selScope.value, frequency: r.frequency || "weekly", language: r.language || null, emailOverride: r.emailOverride || null };
                            ApiClient.ajax({ type: "PUT", url: ApiClient.getUrl("StreamHub/Newsletter/Admin/UserPreferences/" + encodeURIComponent(r.userId)), data: JSON.stringify(payload), contentType: "application/json", dataType: "json" })
                                .then(function () { status.textContent = "Saved " + (r.username || r.userId); })
                                .catch(function (err) { status.textContent = "Save failed: " + ((err && err.message) || "error"); });
                        });
                        tbody.appendChild(h("tr", { "data-uid": r.userId || "", style: "border-top:1px solid var(--faserf-border);" }, [
                            h("td", { style: "padding:6px;", text: r.username || "" }), h("td", { style: "text-align:center;" }, chkEn),
                            h("td", { style: "text-align:center;" }, chkW), h("td", { style: "text-align:center;" }, selScope), h("td", { style: "text-align:center;" }, saveBtn)
                        ]));
                    });
                    container.replaceChildren(h("table", { style: "width:100%;border-collapse:collapse;font-size:13px;" }, [thead, tbody]));
                }).catch(function (err) { status.textContent = "Load failed: " + ((err && err.message) || "error"); });
            });
        }

        page.querySelector("#btnPreviewNewsletter").addEventListener("click", function () {
            var statusEl = page.querySelector("#newsletterTestStatus");
            statusEl.innerText = "Generating newsletter preview...";
            ApiClient.ajax({
                type: "GET",
                url: ApiClient.getUrl("StreamHub/Newsletter/Preview" + buildNewsletterTestQuery(false)),
                dataType: "json"
            }).then(function (res) {
                statusEl.innerText = "Preview ready.";
                page.querySelector("#newsletterPreviewMeta").innerText = "Subject: " + (res.Subject || "") + " (" + (res.Movies || 0) + " movies, " + (res.Series || 0) + " series)";
                page.querySelector("#newsletterPreviewFrame").srcdoc = res.Html || "";
                page.querySelector("#newsletterPreviewWrap").style.display = "block";
            }).catch(function (err) {
                statusEl.innerText = "Preview failed: " + ((err && err.message) || "error");
            });
        });

        page.querySelector("#btnSendTestNewsletter").addEventListener("click", function () {
            var statusEl = page.querySelector("#newsletterTestStatus");
            statusEl.innerText = "Sending live test newsletter...";
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Newsletter/Test" + buildNewsletterTestQuery(true)),
                dataType: "json"
            }).then(function (res) {
                statusEl.innerText = (res && res.Message) ? res.Message : "Test request completed.";
            }).catch(function (err) {
                statusEl.innerText = "Live test failed: " + ((err && err.message) || "error");
            });
        });
    };
})(window.StreamHubConfigPage = window.StreamHubConfigPage || {});
