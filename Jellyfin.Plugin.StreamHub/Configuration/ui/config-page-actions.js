(function (ns) {
    "use strict";
    ns.renderMiscSubs = function renderMiscSubs(page) {
                    var listEl = page.querySelector("#miscSubsList");
                    if (!listEl) return;
                    var subs = window._miscSubs || [];
                    if (subs.length === 0) {
                        listEl.innerHTML = "<div class='fieldDescription'>No manual subscriptions configured.</div>";
                        return;
                    }
                    listEl.innerHTML = subs.map(function (s, idx) {
                        return "<div style='display:flex;align-items:center;justify-content:space-between;padding:4px 8px;margin-bottom:4px;background:rgba(255,255,255,0.05);border-radius:4px;'>" +
                            "<span><b>" + (s.Provider || "Eporner") + "</b> [" + (s.Type || "Keyword") + "]: " + (s.Query || "") + "</span>" +
                            "<button type='button' class='raised btnRemoveMiscSub' data-idx='" + idx + "' style='padding:2px 8px;cursor:pointer;'>Remove</button>" +
                            "</div>";
                    }).join("");
                    listEl.querySelectorAll(".btnRemoveMiscSub").forEach(function (btn) {
                        btn.addEventListener("click", function () {
                            var i = parseInt(this.getAttribute("data-idx"), 10);
                            window._miscSubs.splice(i, 1);
                            renderMiscSubs(page);
                        });
                    });
                }


    ns.bindConfigActions = function (page, pluginId) {
        var toggleSection = ns.toggleSection;
        var updateRezeroModeVisibility = ns.updateRezeroModeVisibility;
        var renderMiscSubs = ns.renderMiscSubs;
                page.querySelector("#chkEnableRezero").addEventListener("change", function () {
                    toggleSection("chkEnableRezero", "sectionRezeroSettings");
                });
                page.querySelector("#chkEnableOnePace").addEventListener("change", function () {
                    toggleSection("chkEnableOnePace", "sectionOnePaceSettings");
                });
                page.querySelector("#chkEnableNarutoKai").addEventListener("change", function () {
                    toggleSection("chkEnableNarutoKai", "sectionNarutoKaiSettings");
                });
                page.querySelector("#chkEnableBleachKai").addEventListener("change", function () {
                    toggleSection("chkEnableBleachKai", "sectionBleachKaiSettings");
                });
                page.querySelector("#chkEnableConsumet").addEventListener("change", function () {
                    toggleSection("chkEnableConsumet", "sectionConsumetSettings");
                });
                page.querySelector("#chkEnableMediathek").addEventListener("change", function () {
                    toggleSection("chkEnableMediathek", "sectionMediathekSettings");
                });
                page.querySelector("#chkAiSearchEnabled").addEventListener("change", function () {
                    toggleSection("chkAiSearchEnabled", "sectionAiSearchSettings");
                });
                page.querySelector("#btnAiRebuildIndex").addEventListener("click", function () {
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("AiSearch/RebuildIndex") }).then(function () {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Semantic vector index rebuild triggered." });
                    }).catch(function () {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Failed to trigger semantic index rebuild." });
                    });
                });
                page.querySelector("#btnMediathekSmartRequest").addEventListener("click", function () {
                    var q = page.querySelector("#txtMediathekReqQuery").value.trim();
                    var ch = page.querySelector("#txtMediathekReqChannel").value.trim();
                    if (!q) { Dashboard.alert({ message: "Please enter a Mediathek show or topic query." }); return; }
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({
                        type: "POST",
                        url: ApiClient.getUrl("StreamHub/Mediathek/Request"),
                        contentType: "application/json",
                        data: JSON.stringify({ Name: q, Query: q, Channel: ch || null })
                    }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        page.querySelector("#txtMediathekReqQuery").value = "";
                        Dashboard.alert({ message: "Mediathek subscription queued: " + q });
                        loadConfig(page);
                    }).catch(function () {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Failed to queue Mediathek request." });
                    });
                });

                page.querySelector("#selectIntegrationMode").addEventListener("change", function () {
                    updateRezeroModeVisibility(this.value);
                });

                page.querySelector("#btnAddMiscSub").addEventListener("click", function () {
                    var q = page.querySelector("#txtMiscSubQuery").value.trim();
                    if (!q) { Dashboard.alert({ message: "Please enter a keyword, creator, or URL." }); return; }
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
                        Dashboard.alert({ message: data.enforced ? "User isolation enforced." : "Misc module is disabled." });
                    }).catch(function () {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Failed to enforce user isolation." });
                    });
                });

                page.querySelector("#btnMiscSyncNow").addEventListener("click", function () {
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("StreamHub/Misc/Sync") }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        var data = typeof res === "string" ? JSON.parse(res) : res;
                        Dashboard.alert({ message: "Misc sync completed: " + (data.synced || 0) + " item(s) synced." });
                    }).catch(function () {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Misc sync failed." });
                    });
                });

                page.querySelector("#btnVpnTestWake").addEventListener("click", function () {
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({ type: "POST", url: ApiClient.getUrl("AnimeKai/Vpn/Start") }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        var data = typeof res === "string" ? JSON.parse(res) : res;
                        var st = data.Status || data.status || {};
                        var c = st.ConsumetProxyStatus || st.consumetProxyStatus || {};
                        page.querySelector("#vpnStatusBadge").innerHTML = "Started: <b>" + (data.Started || data.started) + "</b> | Proxy: <b>" + (st.ProxyReachable || st.proxyReachable) + "</b> | Exit IP: <code>" + (c.exitIp || "-") + "</code>";
                    }).catch(function (err) {
                        Dashboard.hideLoadingMsg();
                        page.querySelector("#vpnStatusBadge").innerText = "Error: " + ((err && err.message) || JSON.stringify(err));
                    });
                });

                page.querySelector("#btnManualSync").addEventListener("click", function () {
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({
                        type: "POST",
                        url: ApiClient.getUrl("AnimeKai/Sync")
                    }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        var data = typeof res === "string" ? JSON.parse(res) : res;
                        var msg = (data && data.message) ? data.message : "Synchronization finished.";
                        Dashboard.alert({ message: msg });
                        loadConfig(page);
                    }).catch(function (err) {
                        Dashboard.hideLoadingMsg();
                        var errMsg = (err && err.message) ? err.message : JSON.stringify(err);
                        Dashboard.alert({ message: "Sync failed: " + errMsg });
                    });
                });

                var latestPlanId = null;
                function renderMigrationReport(report) {
                    latestPlanId = report && report.PlanId ? report.PlanId : null;
                    var s = report.Summary || {};
                    var gb = ((s.TotalReclaimableBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
                    page.querySelector("#migrationSummary").innerHTML =
                        "Plan: <code>" + (latestPlanId || "-") + "</code> | Anime: <b>" + (s.TotalAnimeTitles || 0) + "</b> | Eligible: <b>" + (s.EligibleItems || 0) +
                        "</b> | Warnings: <b style='color:#f0ad4e'>" + (s.WarnedItems || 0) + "</b> | Not Found: <b>" + (s.NotFoundItems || 0) +
                        "</b> | Reclaimable: <b>" + gb + " GB</b>";
                    var html = "<table style='width:100%; border-collapse:collapse;'><thead><tr><th align='left'>Title</th><th align='left'>Type</th><th align='left'>Eligible</th><th align='left'>Warn</th><th align='left'>GB</th><th align='left'>Override Warnings</th></tr></thead><tbody>";
                    (report.Titles || []).forEach(function (t) {
                        var tGb = ((t.ReclaimableBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
                        var warnText = (t.Warnings && t.Warnings.length) ? "<div style='color:#f0ad4e;font-size:0.85em'>" + t.Warnings.join("; ") + "</div>" : "";
                        var chk = (t.WarnedCount > 0) ? "<input type='checkbox' class='chkMigrationOverride' data-key='" + t.Key + "' /> Force" : "-";
                        html += "<tr style='border-top:1px solid rgba(255,255,255,0.08)'><td>" + t.Title + warnText + "</td><td>" + t.MediaType + "</td><td>" + t.EligibleCount + "</td><td>" + t.WarnedCount + "</td><td>" + tGb + "</td><td>" + chk + "</td></tr>";
                    });
                    html += "</tbody></table>";
                    page.querySelector("#migrationResults").innerHTML = html;
                    page.querySelector("#btnMigrationExecute").disabled = !latestPlanId || ((s.EligibleItems || 0) === 0 && (s.WarnedItems || 0) === 0);
                }

                page.querySelector("#btnMigrationDryRun").addEventListener("click", function () {
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({
                        type: "POST",
                        url: ApiClient.getUrl("AnimeKai/Migration/DryRun"),
                        contentType: "application/json",
                        data: JSON.stringify({ SourceRoot: page.querySelector("#txtMigrationSourceRoot").value.trim() || "/data/cloud_pool", IncludeSeries: true, IncludeMovies: true })
                    }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        renderMigrationReport(typeof res === "string" ? JSON.parse(res) : res);
                    }).catch(function (err) {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Dry-Run failed: " + ((err && err.message) || JSON.stringify(err)) });
                    });
                });

                page.querySelector("#btnMigrationExecute").addEventListener("click", function () {
                    if (!latestPlanId) return;
                    var overrides = Array.prototype.slice.call(page.querySelectorAll(".chkMigrationOverride:checked")).map(function (el) { return el.getAttribute("data-key"); });
                    if (!confirm("Execute migration for Plan " + latestPlanId + "? Verified .strm files will be created and eligible rclone source files will be PERMANENTLY DELETED.")) return;
                    Dashboard.showLoadingMsg();
                    ApiClient.ajax({
                        type: "POST",
                        url: ApiClient.getUrl("AnimeKai/Migration/Execute"),
                        contentType: "application/json",
                        data: JSON.stringify({ PlanId: latestPlanId, ConfirmDelete: true, OverrideKeys: overrides })
                    }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        var data = typeof res === "string" ? JSON.parse(res) : res;
                        renderMigrationReport(data);
                        var freed = (((data.Summary || {}).FreedBytes || 0) / (1024 * 1024 * 1024)).toFixed(2);
                        Dashboard.alert({ message: "Migration complete. Freed " + freed + " GB." });
                    }).catch(function (err) {
                        Dashboard.hideLoadingMsg();
                        Dashboard.alert({ message: "Migration failed: " + ((err && err.message) || JSON.stringify(err)) });
                    });
                });

                // On-Demand AI Recommendations UI
                var recUsersCache = [];
                function renderRecLibraries(userId) {
                    var container = page.querySelector("#recLibrariesContainer");
                    var user = recUsersCache.find(function (u) { return (u.Id || u.id) === userId; });
                    var libs = user ? (user.Libraries || user.libraries || []) : [];
                    container.innerHTML = libs.map(function (lib) {
                        var id = lib.Id || lib.id;
                        var name = lib.Name || lib.name;
                        var checked = (lib.SelectedByDefault || lib.selectedByDefault) ? "checked" : "";
                        return "<label style='display:inline-flex;align-items:center;gap:6px;cursor:pointer;'><input type='checkbox' class='chkRecLib' value='" + id + "' " + checked + " /> " + name + "</label>";
                    }).join("");
                }

                function loadRecDismissals(userId) {
                    if (!userId) return;
                    ApiClient.getJSON(ApiClient.getUrl("AnimeKai/Recommendations/Dismissals", { userId: userId })).then(function (items) {
                        items = items || [];
                        page.querySelector("#recDismissedCount").innerText = items.length;
                        var listEl = page.querySelector("#recDismissedList");
                        listEl.innerHTML = items.map(function (d) {
                            var title = d.Title || d.title || "";
                            var reason = d.Reason || d.reason || "already_seen";
                            return "<span style='background:rgba(255,255,255,0.08);padding:4px 8px;border-radius:4px;font-size:0.85em;'>" + title + " (" + reason + ") <a href='#' class='btnUndoDismiss' data-title='" + title.replace(/'/g, "&#39;") + "' style='color:#ff6b6b;margin-left:6px;'>&times;</a></span>";
                        }).join("");
                        Array.prototype.slice.call(listEl.querySelectorAll(".btnUndoDismiss")).forEach(function (btn) {
                            btn.addEventListener("click", function (ev) {
                                ev.preventDefault();
                                var title = btn.getAttribute("data-title");
                                ApiClient.ajax({ type: "DELETE", url: ApiClient.getUrl("AnimeKai/Recommendations/Dismiss", { userId: userId, title: title }) }).then(function () {
                                    loadRecDismissals(userId);
                                });
                            });
                        });
                    }).catch(function () {});
                }

                ApiClient.getJSON(ApiClient.getUrl("AnimeKai/Recommendations/Users")).then(function (users) {
                    recUsersCache = users || [];
                    var sel = page.querySelector("#selectRecUser");
                    sel.innerHTML = recUsersCache.map(function (u) {
                        return "<option value='" + (u.Id || u.id) + "'>" + (u.Name || u.name) + "</option>";
                    }).join("");
                    if (recUsersCache.length > 0) {
                        var firstId = recUsersCache[0].Id || recUsersCache[0].id;
                        renderRecLibraries(firstId);
                        loadRecDismissals(firstId);
                    }
                }).catch(function () {});

                page.querySelector("#selectRecUser").addEventListener("change", function () {
                    renderRecLibraries(this.value);
                    loadRecDismissals(this.value);
                });

                page.querySelector("#btnGenerateRecommendations").addEventListener("click", function () {
                    var userId = page.querySelector("#selectRecUser").value;
                    if (!userId) { Dashboard.alert({ message: "Please select a Jellyfin user." }); return; }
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
                        url: ApiClient.getUrl("AnimeKai/Recommendations/Generate"),
                        contentType: "application/json",
                        data: JSON.stringify(payload)
                    }).then(function (res) {
                        Dashboard.hideLoadingMsg();
                        var data = typeof res === "string" ? JSON.parse(res) : res;
                        var items = data.Items || data.items || [];
                        page.querySelector("#recStatusText").innerText = items.length + " recommendations (" + (data.ModelUsed || data.modelUsed || "") + ")";
                        var grid = page.querySelector("#recResultsGrid");
                        grid.innerHTML = items.map(function (it, idx) {
                            var title = it.Title || it.title || "";
                            var year = it.Year || it.year || "";
                            var eps = it.EpisodeCount || it.episodeCount;
                            var audio = it.AudioInfo || it.audioInfo || "";
                            var reason = it.Reason || it.reason || "";
                            var poster = it.PosterUrl || it.posterUrl || "";
                            var rating = it.Rating || it.rating;
                            var tmdbId = it.TmdbId || it.tmdbId || "";
                            var slug = it.Slug || it.slug || "";
                            var mediaType = it.MediaType || it.mediaType || "series";
                            var imgHtml = poster ? "<img src='" + poster + "' style='width:72px;height:108px;object-fit:cover;border-radius:4px;flex-shrink:0;' />" : "";
                            return "<div class='recCard' data-idx='" + idx + "' style='background:rgba(255,255,255,0.06);border:1px solid rgba(255,255,255,0.12);border-radius:8px;padding:12px;display:flex;flex-direction:column;gap:8px;'>" +
                                "<div style='display:flex;gap:10px;'>" + imgHtml +
                                "<div style='flex:1;min-width:0;'><div style='font-weight:700;font-size:1em;'>" + title + (year ? " (" + year + ")" : "") + "</div>" +
                                "<div style='font-size:0.82em;opacity:0.8;margin-top:2px;'>" + mediaType + (eps ? " &bull; " + eps + " eps" : "") + (rating ? " &bull; &#9733; " + Number(rating).toFixed(1) : "") + "</div>" +
                                (audio ? "<div style='font-size:0.8em;color:#4fc3f7;margin-top:2px;'>" + audio + "</div>" : "") +
                                "</div></div>" +
                                "<div style='font-size:0.86em;line-height:1.4;opacity:0.92;'>" + reason + "</div>" +
                                "<div style='display:flex;gap:8px;margin-top:auto;'>" +
                                "<button type='button' class='raised button-submit btnRecRequest' data-title='" + title.replace(/'/g, "&#39;") + "' data-slug='" + slug + "' data-tmdb='" + tmdbId + "' data-type='" + mediaType + "' style='padding:6px 10px;font-size:0.82em;'>Request</button>" +
                                "<button type='button' class='raised btnRecDismiss' data-title='" + title.replace(/'/g, "&#39;") + "' style='padding:6px 10px;font-size:0.82em;'>Already Seen / Dismiss</button>" +
                                "</div></div>";
                        }).join("");

                        Array.prototype.slice.call(grid.querySelectorAll(".btnRecRequest")).forEach(function (btn) {
                            btn.addEventListener("click", function () {
                                var tmdbRaw = btn.getAttribute("data-tmdb");
                                btn.disabled = true;
                                btn.innerText = "Requesting...";
                                ApiClient.ajax({
                                    type: "POST",
                                    url: ApiClient.getUrl("AnimeKai/Recommendations/Request"),
                                    contentType: "application/json",
                                    data: JSON.stringify({
                                        UserId: userId,
                                        Title: btn.getAttribute("data-title"),
                                        Slug: btn.getAttribute("data-slug") || null,
                                        TmdbId: tmdbRaw ? parseInt(tmdbRaw, 10) : null,
                                        MediaType: btn.getAttribute("data-type") || "series"
                                    })
                                }).then(function () {
                                    btn.innerText = "Requested";
                                }).catch(function () {
                                    btn.disabled = false;
                                    btn.innerText = "Retry Request";
                                });
                            });
                        });

                        Array.prototype.slice.call(grid.querySelectorAll(".btnRecDismiss")).forEach(function (btn) {
                            btn.addEventListener("click", function () {
                                var title = btn.getAttribute("data-title");
                                ApiClient.ajax({
                                    type: "POST",
                                    url: ApiClient.getUrl("AnimeKai/Recommendations/Dismiss"),
                                    contentType: "application/json",
                                    data: JSON.stringify({ UserId: userId, Title: title, Reason: "already_seen" })
                                }).then(function () {
                                    var card = btn.closest(".recCard");
                                    if (card) card.remove();
                                    loadRecDismissals(userId);
                                });
                            });
                        });
                    }).catch(function (err) {
                        Dashboard.hideLoadingMsg();
                        page.querySelector("#recStatusText").innerText = "Failed: " + ((err && err.message) || "Check OmniRoute config");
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
                page.querySelector("#btnWarmCatalogCache").addEventListener("click", function () {
                    runStreamingAction("POST", "StreamHub/Cache/Warm", "Catalog cache warm-up");
                });
                page.querySelector("#btnClearCatalogCache").addEventListener("click", function () {
                    runStreamingAction("POST", "StreamHub/Cache/Clear", "Catalog cache clear");
                });
                page.querySelector("#btnClearSearchHistory").addEventListener("click", function () {
                    runStreamingAction("POST", "StreamHub/SearchResults/Clear", "Search history clear");
                });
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
                        var rec = page.querySelector("#txtNewsletterTestRecipient").value.trim();
                        if (rec) params.push("recipient=" + encodeURIComponent(rec));
                    }
                    var sinceDate = page.querySelector("#txtNewsletterTestSinceDate").value.trim();
                    if (sinceDate) params.push("sinceDate=" + encodeURIComponent(sinceDate));
                    var days = page.querySelector("#txtNewsletterTestDays").value.trim();
                    if (days) params.push("days=" + encodeURIComponent(days));
                    return params.length ? "?" + params.join("&") : "";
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
