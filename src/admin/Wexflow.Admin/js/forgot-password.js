window.ForgotPassword = function () {
    "use strict";

    let updateLanguage = function (language) {
        document.getElementById("help").innerHTML = language.get("help");
        document.getElementById("about").innerHTML = language.get("about");
        document.getElementById("lbl-username").innerHTML = language.get("username");
        document.getElementById("btn-submit").value = language.get("submit");

        let lblNewPassword = document.getElementById("lbl-new-password");
        let lblConfirmPassword = document.getElementById("lbl-confirm-password");
        let btnConfirm = document.getElementById("btn-confirm");
        if (lblNewPassword) {
            lblNewPassword.innerHTML = language.get("lbl-new-password");
        }
        if (lblConfirmPassword) {
            lblConfirmPassword.innerHTML = language.get("confirm-password-text-label");
        }
        if (btnConfirm) {
            btnConfirm.value = language.get("btn-reset-password");
        }
    };

    let language = new window.Language("lang", updateLanguage);
    language.init();

    let uri = window.Common.trimEnd(window.Settings.Uri, "/");
    let params = new URLSearchParams(window.location.search);
    let resetToken = params.get("token");

    let requestTable = document.getElementById("request-table");
    let confirmTable = document.getElementById("confirm-table");
    let txtUsername = document.getElementById("txt-username");
    let btnSubmit = document.getElementById("btn-submit");
    let txtNewPassword = document.getElementById("txt-new-password");
    let txtConfirmPassword = document.getElementById("txt-confirm-password");
    let btnConfirm = document.getElementById("btn-confirm");

    if (resetToken) {
        requestTable.style.display = "none";
        confirmTable.style.display = "table";
    }

    btnSubmit.onclick = function () {
        sendEmail();
    };

    txtUsername.onkeyup = function (e) {
        e.preventDefault();
        if (e.key === "Enter") {
            sendEmail();
        }
    };

    if (btnConfirm) {
        btnConfirm.onclick = function () {
            confirmReset();
        };
    }

    if (txtConfirmPassword) {
        txtConfirmPassword.onkeyup = function (e) {
            e.preventDefault();
            if (e.key === "Enter") {
                confirmReset();
            }
        };
    }

    function sendEmail() {
        btnSubmit.disabled = true;

        let username = txtUsername.value.trim();

        if (username === "") {
            window.Common.toastInfo(language.get("enter-username"));
            btnSubmit.disabled = false;
            return;
        }

        fetch(uri + "/reset-password?u=" + encodeURIComponent(username), {
            method: "POST"
        })
            .then(function (response) {
                if (response.status === 429) {
                    window.Common.toastError(language.get("fp-too-many-requests"));
                    btnSubmit.disabled = false;
                    return null;
                }
                return response.json();
            })
            .then(function (val) {
                if (val === null) {
                    return;
                }
                if (val === true) {
                    window.Common.toastSuccess(language.get("fp-success"));
                    setTimeout(function () {
                        window.Common.redirectToLoginPage();
                    }, 5000);
                } else {
                    window.Common.toastError(language.get("fp-error"));
                    btnSubmit.disabled = false;
                }
            })
            .catch(function () {
                window.Common.toastError(language.get("fp-error"));
                btnSubmit.disabled = false;
            });
    }

    function confirmReset() {
        btnConfirm.disabled = true;

        let newPassword = txtNewPassword.value;
        let confirmPassword = txtConfirmPassword.value;

        if (!newPassword || newPassword.length < 12) {
            window.Common.toastInfo(language.get("fp-password-min-length"));
            btnConfirm.disabled = false;
            return;
        }

        if (newPassword !== confirmPassword) {
            window.Common.toastInfo(language.get("toast-password-error"));
            btnConfirm.disabled = false;
            return;
        }

        fetch(uri + "/confirm-password-reset", {
            method: "POST",
            headers: {
                "Content-Type": "application/json"
            },
            body: JSON.stringify({
                token: resetToken,
                newPassword: newPassword
            })
        })
            .then(function (response) {
                if (response.status === 429) {
                    window.Common.toastError(language.get("fp-confirm-too-many-requests"));
                    btnConfirm.disabled = false;
                    return null;
                }
                return response.json();
            })
            .then(function (val) {
                if (val === null) {
                    return;
                }
                if (val === true) {
                    window.Common.toastSuccess(language.get("fp-reset-success"));
                    setTimeout(function () {
                        window.Common.redirectToLoginPage();
                    }, 3000);
                } else {
                    window.Common.toastError(language.get("fp-invalid-token"));
                    btnConfirm.disabled = false;
                }
            })
            .catch(function () {
                window.Common.toastError(language.get("fp-reset-error"));
                btnConfirm.disabled = false;
            });
    }
};