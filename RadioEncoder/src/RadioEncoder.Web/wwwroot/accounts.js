/* ============================================================
   SESSION ET DROITS
   Chargé avant dashboard.js. Le serveur contrôle chaque commande :
   ici, on ne fait que l'affichage.
   ============================================================ */

const PIN_LENGTH = 6;
const ROLES = ["viewer", "operator", "admin"];

const ROLE_LABELS = {
    viewer: "Lecture",
    operator: "Opérateur",
    admin: "Admin"
};

/* Bien en dessous des 15 min avant verrouillage. */
const ACTIVITY_INTERVAL_MS = 60000;

let sessionUser = null;
let lastActivitySent = 0;

function hasRole(role) {
    return sessionUser !== null
        && ROLES.indexOf(sessionUser.role) >= ROLES.indexOf(role);
}


async function requestJson(url, options = {}) {

    const response = await fetch(url, { cache: "no-store", ...options });
    const result = await response.json();

    if (!response.ok) {
        const error = new Error(result.message || result.error || `HTTP ${response.status}`);
        error.code = result.error;
        throw error;
    }

    return result;
}


function postJson(url, body) {
    return requestJson(url, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body)
    });
}


/* Appelé à chaque lecture de l'état : suit aussi le verrouillage automatique. */
function renderSession(user) {

    const previous = sessionUser;
    sessionUser = user ?? null;

    const locked = sessionUser === null;
    const button = document.getElementById("session-button");

    button.textContent = locked ? "🔒 DÉVERROUILLER" : "VERROUILLER";
    button.classList.toggle("locked", locked);

    document.getElementById("session-user").textContent = locked
        ? "COMMANDES VERROUILLÉES"
        : `${sessionUser.name} · ${ROLE_LABELS[sessionUser.role]}`;

    for (const element of document.querySelectorAll("[data-role]")) {
        element.hidden = !hasRole(element.dataset.role);
    }

    /* Une page réservée ne reste pas affichée après le verrouillage. */
    if (document.querySelector(".nav-button.active[hidden]")) {
        document.querySelector('[data-page="dashboard-page"]').click();
    }

    if (previous?.id !== sessionUser?.id || previous?.role !== sessionUser?.role) {
        document.getElementById("accounts-list").replaceChildren();
        document.getElementById("journal-list").replaceChildren();
    }
}


function signalActivity() {

    const now = Date.now();

    if (sessionUser === null || now - lastActivitySent < ACTIVITY_INTERVAL_MS) {
        return;
    }

    lastActivitySent = now;
    postJson("/api/session/activity", {}).catch(() => {});
}

document.addEventListener("pointerdown", signalActivity);
document.addEventListener("keydown", signalActivity);


/* ============================================================
   CLAVIER NUMÉRIQUE
   ============================================================ */

const keypad = {
    modal: document.getElementById("keypad-modal"),
    title: document.getElementById("keypad-title"),
    message: document.getElementById("keypad-message"),
    dots: document.getElementById("keypad-dots"),
    error: document.getElementById("keypad-error"),
    keys: document.getElementById("keypad-keys"),
    pin: "",
    busy: false,
    check: null,
    close: null
};

function renderKeypad() {

    [...keypad.dots.children].forEach((dot, index) => {
        dot.classList.toggle("filled", index < keypad.pin.length);
    });

    keypad.dots.setAttribute(
        "aria-label",
        `${keypad.pin.length} chiffres saisis sur ${PIN_LENGTH}`
    );
}


/*
 * Demande un code. check(code), facultatif, le vérifie : son erreur
 * s'affiche et la saisie recommence. Rend le code, ou null si annulé.
 */
function askPin(title, message, check = null, error = "") {

    keypad.title.textContent = title;
    keypad.message.textContent = message;
    keypad.error.textContent = error;
    keypad.pin = "";
    keypad.busy = false;
    keypad.check = check;
    keypad.modal.hidden = false;
    renderKeypad();
    keypad.keys.querySelector("button").focus();

    return new Promise((resolve) => {
        keypad.close = (result) => {
            keypad.close = null;
            keypad.pin = "";
            keypad.modal.hidden = true;
            resolve(result);
        };
    });
}


async function pressKey(key) {

    if (keypad.busy || keypad.close === null) {
        return;
    }

    if (key === "cancel") {
        keypad.close(null);
        return;
    }

    keypad.pin = key === "delete"
        ? keypad.pin.slice(0, -1)
        : keypad.pin + key;

    keypad.error.textContent = "";
    renderKeypad();

    if (keypad.pin.length < PIN_LENGTH) {
        return;
    }

    const pin = keypad.pin;

    keypad.busy = true;

    try {

        await keypad.check?.(pin);
        keypad.close(pin);

    } catch (error) {

        keypad.pin = "";
        keypad.error.textContent = error.message;
        renderKeypad();

    } finally {

        keypad.busy = false;
    }
}


keypad.keys.addEventListener("click", (event) => {

    const key = event.target.closest("button")?.dataset.key;

    if (key) {
        pressKey(key);
    }
});

document.addEventListener("keydown", (event) => {

    if (keypad.modal.hidden || event.ctrlKey || event.altKey || event.metaKey) {
        return;
    }

    const key = { Backspace: "delete", Escape: "cancel" }[event.key]
        ?? (/^[0-9]$/.test(event.key) ? event.key : null);

    if (key) {
        event.preventDefault();
        pressKey(key);
    }
});


/* Nouveau code, saisi deux fois. */
async function askNewPin(name, error = "") {

    while (true) {

        const pin = await askPin("NOUVEAU CODE", `Code à 6 chiffres pour ${name}`, null, error);

        if (pin === null) {
            return null;
        }

        const confirmed = await askPin("CONFIRMER LE CODE", "Saisir le même code une seconde fois");

        if (confirmed === null || confirmed === pin) {
            return confirmed;
        }

        error = "Les deux codes sont différents.";
    }
}


/* Redemande un code tant que le serveur le juge trop simple. */
async function submitNewPin(name, submit) {

    let error = "";

    while (true) {

        const pin = await askNewPin(name, error);

        if (pin === null) {
            return false;
        }

        try {

            await submit(pin);
            return true;

        } catch (failure) {

            if (failure.code !== "simple_pin") {
                throw failure;
            }

            error = failure.message;
        }
    }
}


/* ============================================================
   DÉVERROUILLAGE
   ============================================================ */

const userPicker = {
    modal: document.getElementById("user-modal"),
    list: document.getElementById("user-list")
};

const setup = {
    modal: document.getElementById("setup-modal"),
    form: document.getElementById("setup-form"),
    name: document.getElementById("setup-name")
};

async function unlock(account) {

    userPicker.modal.hidden = true;

    const pin = await askPin(account.name.toUpperCase(), "Saisir son code", async (code) => {
        await postJson("/api/session/unlock", { id: account.id, pin: code });
    });

    if (pin !== null) {
        lastActivitySent = Date.now();
        await updateDashboard();
        updateRecordingStatus();
    }
}


async function toggleSession() {

    try {

        if (sessionUser !== null) {
            await postJson("/api/session/lock", {});
            await updateDashboard();
            updateRecordingStatus();
            return;
        }

        const session = await requestJson("/api/session");

        if (session.setup_required) {
            setup.modal.hidden = false;
            setup.name.focus();
            return;
        }

        userPicker.list.replaceChildren(...session.accounts.map((account) => {

            const button = document.createElement("button");

            button.type = "button";
            button.className = "user-button";
            button.textContent = account.name;
            button.addEventListener("click", () => unlock(account));

            return button;
        }));

        userPicker.modal.hidden = false;
        userPicker.list.querySelector("button")?.focus();

    } catch (error) {

        console.error("Erreur session :", error);
        alert(`Action impossible.\n\n${error.message}`);
    }
}


/* Premier lancement : le code d'installation prouve l'accès à la machine. */
async function createFirstAdmin(event) {

    event.preventDefault();

    const name = setup.name.value.trim();

    if (!name) {
        return;
    }

    setup.modal.hidden = true;

    let error = "";

    while (true) {

        const code = await askPin(
            "CODE D'INSTALLATION",
            "Code à 6 chiffres écrit dans les logs du dashboard",
            null,
            error
        );

        if (code === null) {
            return;
        }

        try {

            await submitNewPin(name, (pin) => postJson("/api/setup", { code, name, pin }));
            lastActivitySent = Date.now();
            await updateDashboard();
            updateRecordingStatus();
            return;

        } catch (failure) {

            if (failure.code !== "wrong_code" && failure.code !== "too_many_attempts") {
                alert(`Compte non créé.\n\n${failure.message}`);
                return;
            }

            error = failure.message;
        }
    }
}


document.getElementById("session-button").addEventListener("click", toggleSession);
setup.form.addEventListener("submit", createFirstAdmin);

document.getElementById("setup-cancel").addEventListener("click", () => {
    setup.modal.hidden = true;
});

document.getElementById("user-cancel").addEventListener("click", () => {
    userPicker.modal.hidden = true;
});

document.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
        userPicker.modal.hidden = true;
        setup.modal.hidden = true;
    }
});


/* ============================================================
   COMPTES
   ============================================================ */

function accountRow(account) {

    const row = document.createElement("div");
    const name = document.createElement("strong");
    const role = document.createElement("select");
    const pin = document.createElement("button");
    const remove = document.createElement("button");

    row.className = "account-row";
    name.textContent = account.name;

    role.className = "settings-select";
    role.setAttribute("aria-label", `Rôle de ${account.name}`);
    role.append(...ROLES.map((value) => new Option(ROLE_LABELS[value], value)));
    role.value = account.role;

    pin.type = "button";
    pin.className = "modal-button";
    pin.textContent = "CHANGER LE CODE";

    remove.type = "button";
    remove.className = "modal-button danger";
    remove.textContent = "SUPPRIMER";

    role.addEventListener("change", () => changeAccounts(
        () => postJson(`/api/accounts/${account.id}/role`, { role: role.value })
    ));

    pin.addEventListener("click", () => changeAccounts(
        () => submitNewPin(
            account.name,
            (code) => postJson(`/api/accounts/${account.id}/pin`, { pin: code })
        )
    ));

    remove.addEventListener("click", () => {
        if (confirm(`Supprimer le compte ${account.name} ?`)) {
            changeAccounts(() => postJson(`/api/accounts/${account.id}/delete`, {}));
        }
    });

    row.append(name, role, pin, remove);

    return row;
}


async function loadAccounts() {

    const { accounts } = await requestJson("/api/accounts");

    document.getElementById("accounts-list").replaceChildren(...accounts.map(accountRow));
}


async function changeAccounts(change) {

    try {

        await change();

    } catch (error) {

        console.error("Erreur comptes :", error);
        alert(`Compte non modifié.\n\n${error.message}`);
    }

    /* Changer son propre code ou son rôle peut faire perdre l'accès à cette page. */
    await updateDashboard();

    if (hasRole("admin")) {
        await loadAccounts().catch((error) => console.error("Erreur comptes :", error));
    }
}


document.getElementById("account-form").addEventListener("submit", (event) => {

    event.preventDefault();

    const field = document.getElementById("account-name");
    const name = field.value.trim();
    const role = document.getElementById("account-role").value;

    if (!name) {
        return;
    }

    changeAccounts(async () => {
        if (await submitNewPin(name, (pin) => postJson("/api/accounts", { name, role, pin }))) {
            field.value = "";
        }
    });
});


/* ============================================================
   JOURNAL
   ============================================================ */

const JOURNAL_CATEGORIES = {
    account: "Comptes",
    stream: "Diffusion",
    recording: "Enregistrement",
    audio: "Audio",
    settings: "Réglages"
};

const journalDay = document.getElementById("journal-day");
const journalCategory = document.getElementById("journal-category");

journalCategory.append(
    ...Object.entries(JOURNAL_CATEGORIES).map(([value, label]) => new Option(label, value))
);

function journalRow(entry) {

    const row = document.createElement("tr");

    const cells = [
        new Date(entry.time).toLocaleTimeString("fr-FR"),
        JOURNAL_CATEGORIES[entry.category] ?? entry.category,
        entry.actor ?? "Encodeur",
        entry.message
    ];

    row.append(...cells.map((text) => {
        const cell = document.createElement("td");
        cell.textContent = text;
        return cell;
    }));

    return row;
}


async function loadJournal() {

    const empty = document.getElementById("journal-empty");
    const query = new URLSearchParams({
        day: journalDay.value,
        category: journalCategory.value
    });

    try {

        const journal = await requestJson(`/api/journal?${query}`);

        journalDay.value = journal.day;
        document.getElementById("journal-list").replaceChildren(...journal.entries.map(journalRow));
        empty.textContent = "Aucun événement ce jour-là.";
        empty.hidden = journal.entries.length > 0;

    } catch (error) {

        console.error("Erreur journal :", error);
        document.getElementById("journal-list").replaceChildren();
        empty.textContent = error.code === "service_unavailable"
            ? "Journal indisponible : le service d'encodage est injoignable."
            : error.message;
        empty.hidden = false;
    }
}


journalDay.addEventListener("change", loadJournal);
journalCategory.addEventListener("change", loadJournal);
document.getElementById("journal-refresh").addEventListener("click", loadJournal);

document.querySelector('[data-page="journal-page"]').addEventListener("click", () => {
    /* Vide : le jour courant, à l'heure de l'encodeur. */
    journalDay.value = "";
    loadJournal();
});

document.querySelector('[data-page="accounts-page"]').addEventListener("click", () => {
    loadAccounts().catch((error) => alert(`Comptes illisibles.\n\n${error.message}`));
});
