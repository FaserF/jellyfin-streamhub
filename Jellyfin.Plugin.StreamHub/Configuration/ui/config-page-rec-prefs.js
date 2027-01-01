(function (ns) {
    "use strict";

    function toast(message, variant) {
        var ui = window.FaserFJellyfinUI;
        if (ui && typeof ui.showToast === "function") ui.showToast(message, variant);
    }

    var origBind = ns.bindConfigActions;
    ns.bindConfigActions = function (page, pluginId) {
        if (typeof origBind === "function") {
            origBind(page, pluginId);
        }

        var btnAdd = page.querySelector("#btnRecManualDismissAdd");
        if (!btnAdd) return;
        btnAdd.addEventListener("click", function () {
            var userSel = page.querySelector("#selectRecUser");
            var titleInput = page.querySelector("#txtRecManualDismissTitle");
            var reasonSel = page.querySelector("#selRecManualDismissReason");
            var userId = userSel ? userSel.value : "";
            var title = titleInput ? titleInput.value.trim() : "";
            var reason = reasonSel ? (reasonSel.value || "already_seen") : "already_seen";
            if (!userId || !title) {
                toast("Please select a user and enter a title.", "error");
                return;
            }
            btnAdd.disabled = true;
            ApiClient.ajax({
                type: "POST",
                url: ApiClient.getUrl("StreamHub/Recommendations/Dismiss"),
                contentType: "application/json",
                data: JSON.stringify({ UserId: userId, Title: title, Reason: reason })
            }).then(function () {
                btnAdd.disabled = false;
                if (titleInput) titleInput.value = "";
                toast("Saved: " + title + " (" + reason + ")", "ok");
                if (userSel) userSel.dispatchEvent(new Event("change"));
            }).catch(function () {
                btnAdd.disabled = false;
                toast("Failed to save title.", "error");
            });
        });
    };
})(window.StreamHubConfigPage = window.StreamHubConfigPage || {});
