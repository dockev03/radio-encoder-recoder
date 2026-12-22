/* =========================
   CONVERSION dB
   ========================= */

function dbToPercent(db) {

    const minDb = -60;
    const maxDb = 0;

    db = Math.max(
        minDb,
        Math.min(maxDb, db)
    );

    return (
        (db - minDb) /
        (maxDb - minDb)
    ) * 100;
}


/* =========================
   ÉTAT VU
   ========================= */

const meterState = {

    left: {
        displayed: -60,
        peak: -60,
        peakTime: 0
    },

    right: {
        displayed: -60,
        peak: -60,
        peakTime: 0
    }

};


/* =========================
   VU-MÈTRE
   ========================= */

function updateMeter(
    channel,
    targetDb
) {

    const state =
        meterState[channel];

    const now =
        performance.now();


    if (
        targetDb >
        state.displayed
    ) {

        state.displayed =
            targetDb;

    } else {

        state.displayed -= 2.0;

        if (
            state.displayed <
            targetDb
        ) {

            state.displayed =
                targetDb;
        }
    }


    if (
        targetDb >=
        state.peak
    ) {

        state.peak =
            targetDb;

        state.peakTime =
            now;

    } else if (
        now -
        state.peakTime >
        1000
    ) {

        state.peak -= 1.0;

        if (
            state.peak <
            state.displayed
        ) {

            state.peak =
                state.displayed;
        }
    }


    const meter =
        document.getElementById(
            `meter-${channel}`
        );


    const peak =
        document.getElementById(
            `peak-${channel}`
        );


    const value =
        document.getElementById(
            `${channel}-db`
        );


    if (meter) {

        meter.style.width =
            `${dbToPercent(
                state.displayed
            )}%`;
    }


    if (peak) {

        peak.style.left =
            `${dbToPercent(
                state.peak
            )}%`;
    }


    if (value) {

        value.textContent =
            `${targetDb.toFixed(1)} dB`;
    }
}


function resetMeter(channel) {

    const state =
        meterState[channel];


    state.displayed =
        -60;

    state.peak =
        -60;

    state.peakTime =
        0;


    const meter =
        document.getElementById(
            `meter-${channel}`
        );


    const peak =
        document.getElementById(
            `peak-${channel}`
        );


    const value =
        document.getElementById(
            `${channel}-db`
        );


    if (meter) {
        meter.style.width = "0%";
    }


    if (peak) {
        peak.style.left = "0%";
    }


    if (value) {
        value.textContent = "-60.0 dB";
    }
}


/* =========================
   FORMAT UPTIME
   ========================= */

function formatUptime(seconds) {

    if (
        seconds === null ||
        seconds === undefined
    ) {
        return "N/D";
    }


    const days =
        Math.floor(
            seconds / 86400
        );


    const hours =
        Math.floor(
            (seconds % 86400) /
            3600
        );


    const minutes =
        Math.floor(
            (seconds % 3600) /
            60
        );


    if (days > 0) {

        return (
            `${days}j ` +
            `${hours}h ` +
            `${minutes}m`
        );
    }


    return (
        `${hours}h ` +
        `${minutes}m`
    );
}


/* =========================
   STATUS SERVICE
   ========================= */

function setStatus(
    elementId,
    dotId,
    active,
    activeText,
    inactiveText
) {

    const element =
        document.getElementById(
            elementId
        );


    const dot =
        document.getElementById(
            dotId
        );


    if (element) {

        element.textContent =
            active
                ? activeText
                : inactiveText;


        element.classList.toggle(
            "green-text",
            active
        );


        element.classList.toggle(
            "red-text",
            !active
        );
    }


    if (dot) {

        dot.classList.toggle(
            "green",
            active
        );


        dot.classList.toggle(
            "red",
            !active
        );
    }
}


/* =========================
   FORMAT DÉBIT RÉSEAU
   ========================= */

function formatBitrate(
    bitsPerSecond
) {

    if (
        bitsPerSecond === null ||
        bitsPerSecond === undefined ||
        Number.isNaN(
            bitsPerSecond
        )
    ) {

        return "--";
    }


    if (
        bitsPerSecond >=
        1000000000
    ) {

        return (
            (
                bitsPerSecond /
                1000000000
            ).toFixed(2)
            +
            " Gb/s"
        );
    }


    if (
        bitsPerSecond >=
        1000000
    ) {

        return (
            (
                bitsPerSecond /
                1000000
            ).toFixed(2)
            +
            " Mb/s"
        );
    }


    if (
        bitsPerSecond >=
        1000
    ) {

        return (
            (
                bitsPerSecond /
                1000
            ).toFixed(1)
            +
            " Kb/s"
        );
    }


    return (
        Math.round(
            bitsPerSecond
        )
        +
        " b/s"
    );
}


/* =========================
   ALERTES AUDIO
   ========================= */

const ALERT_LABELS = {
    silence: "BLANC EN ENTRÉE",
    left_lost: "CANAL GAUCHE PERDU",
    right_lost: "CANAL DROIT PERDU",
    phase_inverted: "OPPOSITION DE PHASE",
    backup_active: "FICHIER DE SECOURS À L'ANTENNE",
    standby_active: "PC DE SECOURS À L'ANTENNE"
};

function renderAlerts(alerts) {

    document.getElementById("left-sat")
        .classList.toggle("active", alerts.left_clipping === true);

    document.getElementById("right-sat")
        .classList.toggle("active", alerts.right_clipping === true);

    const active = Object.keys(ALERT_LABELS)
        .filter((key) => alerts[key] === true)
        .map((key) => ALERT_LABELS[key]);

    const banner = document.getElementById("audio-alerts");
    const text = active.join(" · ");

    // Réécrire un texte identique le ferait relire par les lecteurs d'écran.
    if (banner.textContent !== text) {
        banner.textContent = text;
    }

    banner.hidden = active.length === 0;
}


/* =========================
   LOUDNESS ET PHASE
   ========================= */

function renderLoudness(audio) {

    const format = (value, digits) =>
        value != null ? value.toFixed(digits) : "--";

    setText("lufs-momentary", format(audio.momentary_lufs, 1));
    setText("lufs-short-term", format(audio.short_term_lufs, 1));
    setText("lufs-integrated", format(audio.integrated_lufs, 1));
    setText("correlation", format(audio.correlation, 2));

    document.getElementById("mono").hidden = audio.mono !== true;
}


/* =========================
   AUDIO TEMPS RÉEL
   ========================= */

let audioRequestRunning = false;

async function updateAudioMeters() {

    if (audioRequestRunning) {
        return;
    }

    audioRequestRunning = true;

    try {

        const response = await fetch("/api/audio", { cache: "no-store" });

        if (!response.ok) {
            throw new Error(`HTTP ${response.status}`);
        }

        const audio = await response.json();

        renderAlerts(audio.alerts ?? {});
        renderLoudness(audio);
        setSignal(audio.signal === true);

        if (audio.source_available !== true) {
            resetMeter("left");
            resetMeter("right");
            return;
        }

        updateMeter("left", Math.max(audio.left_db, -60));
        updateMeter("right", Math.max(audio.right_db, -60));

    } catch (error) {

        renderAlerts({});
        renderLoudness({});
        setSignal(false);
        resetMeter("left");
        resetMeter("right");

    } finally {

        audioRequestRunning = false;
    }
}


function setSignal(present) {

    const text = document.getElementById("signal-status");
    const dot = document.getElementById("signal-dot");

    text.textContent = present ? "PRÉSENT" : "SILENCE";
    text.classList.toggle("green-text", present);
    text.classList.toggle("yellow-text", !present);

    dot.classList.toggle("green", present);
    dot.classList.toggle("yellow", !present);
    dot.classList.remove("red");
}


/* =========================
   DASHBOARD
   ========================= */

const CAPTURE_STATES = {
    stopped: "ARRÊTÉE",
    starting: "DÉMARRAGE",
    running: "ACTIVE",
    lost: "SOURCE PERDUE"
};

const STREAM_STATES = {
    stopped: "ARRÊTÉE",
    waiting_for_audio: "ATTENTE DU SON",
    connecting: "CONNEXION…",
    live: "CONNECTÉ",
    reconnecting: "RECONNEXION…"
};

let defaultDirectorySet = false;

function setText(id, value) {

    document.getElementById(id).textContent = value;
}


function renderLegal(legal) {

    let [label, color] = ["N/D", ""];

    if (legal?.enabled === false) {
        label = "DÉSACTIVÉ";
    } else if (legal?.error) {
        [label, color] = ["EN PANNE", "red"];
    } else if (legal?.recording) {
        [label, color] = [`EN COURS • ${legal.retention_days} J`, "green"];
    } else if (legal) {
        [label, color] = ["EN ATTENTE DE SON", "yellow"];
    }

    setText("legal-status", label);

    const status = document.getElementById("legal-status");
    const dot = document.getElementById("legal-dot");

    for (const name of ["green", "yellow", "red"]) {
        status.classList.toggle(`${name}-text`, color === name);
        dot.classList.toggle(name, color === name);
    }

    const error = document.getElementById("legal-error");

    error.textContent = legal?.error ?? "";
    error.hidden = !error.textContent;
}


function renderBackup(backup) {

    let [label, color] = ["N/D", ""];

    if (backup?.enabled === false) {
        label = "DÉSACTIVÉ";
    } else if (backup?.error) {
        [label, color] = ["INUTILISABLE", "red"];
    } else if (backup?.active) {
        [label, color] = ["À L'ANTENNE", "yellow"];
    } else if (backup) {
        [label, color] = [`PRÊT • ${backup.silence_seconds} S`, "green"];
    }

    setText("backup-status", label);

    const status = document.getElementById("backup-status");
    const dot = document.getElementById("backup-dot");

    for (const name of ["green", "yellow", "red"]) {
        status.classList.toggle(`${name}-text`, color === name);
        dot.classList.toggle(name, color === name);
    }

    const error = document.getElementById("backup-error");

    error.textContent = backup?.error ?? "";
    error.hidden = !error.textContent;
}


const PRIMARY_STATES = {
    live: ["EN DIRECT", "green"],
    stopped: ["ARRÊTÉ", ""],
    failing: ["HORS ANTENNE", "red"],
    unreachable: ["INJOIGNABLE", "red"]
};


function renderStandby(standby) {

    document.getElementById("standby-line").hidden = standby?.enabled !== true;

    const [label, color] = PRIMARY_STATES[standby?.primary] ?? ["N/D", ""];

    // Arrêté volontairement, le principal n'a pas besoin de secours.
    const ready = standby?.primary == null || standby.primary === "stopped"
        ? ""
        : standby.armed ? " • SECOURS PRÊT" : " • SECOURS SUSPENDU";

    setText("standby-status", label + ready);

    const status = document.getElementById("standby-status");
    const dot = document.getElementById("standby-dot");

    for (const name of ["green", "red"]) {
        status.classList.toggle(`${name}-text`, color === name);
        dot.classList.toggle(name, color === name);
    }
}


async function updateDashboard() {

    try {

        const response = await fetch("/api/status", { cache: "no-store" });

        if (!response.ok) {
            throw new Error(`HTTP ${response.status}`);
        }

        renderDashboard(await response.json());

    } catch (error) {

        console.error("Erreur dashboard :", error);
        renderDashboard({});
    }
}


function renderDashboard(data) {

    const capture = data.capture ?? {};
    const stream = data.stream ?? {};
    const system = data.system ?? {};
    const network = data.network ?? {};
    const live = stream.state === "live";

    renderSession(data.user);

    setStatus("service-status", "service-dot", data.service === true, "ACTIF", "INJOIGNABLE");

    setStatus(
        "source-status",
        "source-dot",
        capture.state === "running",
        CAPTURE_STATES.running,
        CAPTURE_STATES[capture.state] ?? "INCONNUE"
    );

    const captureError = document.getElementById("capture-error");

    captureError.textContent = capture.state === "lost" ? capture.error ?? "" : "";
    captureError.hidden = !captureError.textContent;

    renderProcessing(data.processing ?? {}, live);
    renderLegal(data.legal);
    renderBackup(data.backup);
    renderStandby(data.standby);

    /* État global */

    const ready = data.ready === true;

    setText("global-status-text", ready ? "PRÊT POUR LE DIRECT" : "NON PRÊT");
    document.getElementById("global-status-dot").classList.toggle("green", ready);
    document.getElementById("global-status-dot").classList.toggle("red", !ready);
    document.getElementById("global-status").classList.toggle("green-text", ready);

    /* Diffusion */

    const onAir = document.getElementById("on-air");

    onAir.classList.toggle("online", live);
    onAir.classList.toggle("offline", !live);
    setText("on-air-text", live ? "ON AIR" : "OFF AIR");

    const streamStatus = document.getElementById("stream-status");
    const dot = document.createElement("span");

    dot.className = live ? "dot green" : "dot red";

    streamStatus.replaceChildren(dot, live ? "DIRECT EN COURS" : "HORS ANTENNE");
    streamStatus.classList.toggle("online", live);

    const streamError = document.getElementById("stream-error");

    streamError.textContent = live ? "" : stream.error ?? "";
    streamError.hidden = !streamError.textContent;

    streamRequested = stream.requested === true;

    const streamButton = document.getElementById("stream-toggle");

    streamButton.textContent = streamRequested ? "ARRÊTER LA DIFFUSION" : "DÉMARRER LA DIFFUSION";
    streamButton.disabled = streamRequestRunning || data.service !== true || !hasRole("operator");

    renderAutomation(data.automation);
    renderTitles(data.titles ?? []);

    setText("server", stream.server ?? "N/D");
    setText("codec", stream.codec ? `${stream.codec} ${stream.bitrate} kb/s` : "N/D");
    setText("connection-status", STREAM_STATES[stream.state] ?? "N/D");

    const connection = document.getElementById("connection-status");

    connection.classList.toggle("green-text", live);
    connection.classList.toggle("red-text", !live);

    /* Dossier d'enregistrement par défaut */

    const directory = data.recording?.directory;

    if (directory && !defaultDirectorySet) {

        const input = document.getElementById("recording-directory");

        input.value = input.value || directory;
        defaultDirectorySet = true;
    }

    /* Système */

    setText("cpu", system.cpu != null ? `${system.cpu.toFixed(1)} %` : "N/D");
    setText("ram", system.ram != null ? `${system.ram.toFixed(1)} %` : "N/D");
    setText("temperature", system.temperature != null ? `${system.temperature} °C` : "N/D");
    setText("uptime", formatUptime(system.uptime));

    /* Réseau */

    const connected = network.connected === true;
    const networkStatus = document.getElementById("network-status");

    networkStatus.textContent = connected ? "● CONNECTÉ" : "● DÉCONNECTÉ";
    networkStatus.classList.toggle("green-text", connected);
    networkStatus.classList.toggle("red-text", !connected);

    setText("network-details", connected ? `${network.interface} • ${network.ip}` : "AUCUNE CONNEXION");

    const download = document.createElement("span");
    const upload = document.createElement("span");

    download.className = "download";
    upload.className = "upload";
    download.textContent = `↓ ${connected ? formatBitrate(network.download_bps) : "--"}`;
    upload.textContent = `↑ ${connected ? formatBitrate(network.upload_bps) : "--"}`;

    document.getElementById("network-speed").replaceChildren(download, upload);
}


/* =========================
   DIFFUSION ET AUTOMATISATION
   ========================= */

let streamRequested = false;
let streamRequestRunning = false;
let automationRequestRunning = false;

async function toggleStream() {

    const stop = streamRequested;

    if (stop && !confirm("Arrêter la diffusion ?\n\nL'antenne ne recevra plus le studio.")) {
        return;
    }

    streamRequestRunning = true;
    document.getElementById("stream-toggle").disabled = true;

    try {

        await postJson(stop ? "/api/stream/stop" : "/api/stream/start", {});

    } catch (error) {

        console.error("Erreur diffusion :", error);
        alert(`Impossible de ${stop ? "arrêter" : "démarrer"} la diffusion.\n\n${error.message}`);

    } finally {

        streamRequestRunning = false;
        await updateDashboard();
    }
}


function renderAutomation(automation) {

    const known = automation != null;
    const listening = automation?.listening === true;

    let label = "N/D";

    if (known) {
        label = listening ? "EN ÉCOUTE" : "NON CONFIGURÉS";

        if (listening && automation.live != null) {
            label = automation.live ? "DIRECT ANNONCÉ" : "DIRECT RENDU";
        }
    }

    setText("webhook-status", label);
    document.getElementById("webhook-dot").classList.toggle("green", listening);

    const broadcast = document.getElementById("auto-broadcast");
    const record = document.getElementById("auto-record");
    const sound = document.getElementById("auto-record-sound");

    for (const control of [broadcast, record, sound]) {
        control.disabled = !known || automationRequestRunning || !hasRole("admin");
    }

    if (known && !automationRequestRunning) {
        broadcast.checked = automation.auto_broadcast === true;
        record.checked = automation.auto_record === true;
        sound.value = automation.record_processed ? "processed" : "raw";
    }
}


async function saveAutomation(change) {

    automationRequestRunning = true;

    try {

        const result = await postJson("/api/automation", change);

        if (result.saved === false) {
            alert("Réglage appliqué, mais il sera perdu au prochain redémarrage du service.");
        }

    } catch (error) {

        console.error("Erreur automatisation :", error);
        alert(`Impossible de modifier le réglage.\n\n${error.message}`);

    } finally {

        automationRequestRunning = false;
        await updateDashboard();
    }
}


function renderTitles(titles) {

    document.getElementById("titles-empty").hidden = titles.length > 0;

    const items = titles.map((title) => {

        const item = document.createElement("li");
        const time = document.createElement("span");
        const name = document.createElement("strong");

        time.textContent = new Date(title.time).toLocaleTimeString("fr-FR");
        name.textContent = [title.artist, title.title].filter(Boolean).join(" - ");
        item.append(time, name);

        return item;
    });

    document.getElementById("titles-list").replaceChildren(...items);
}


document.getElementById("stream-toggle").addEventListener("click", toggleStream);

document.getElementById("auto-broadcast").addEventListener(
    "change",
    (event) => saveAutomation({ auto_broadcast: event.target.checked })
);

document.getElementById("auto-record").addEventListener(
    "change",
    (event) => saveAutomation({ auto_record: event.target.checked })
);

document.getElementById("auto-record-sound").addEventListener(
    "change",
    (event) => saveAutomation({ record_processed: event.target.value === "processed" })
);


/* =========================
   TRAITEMENT DU SON
   ========================= */

const PROCESSING_STATES = {
    disabled: ["DÉSACTIVÉ", ""],
    starting: ["DÉMARRAGE", "yellow"],
    active: ["ACTIF", "green"],
    fallback: ["EN PANNE, SON BRUT", "red"]
};

let processingEnabled = false;
let processingOnAir = false;
let processingRequestRunning = false;

function renderProcessing(processing, live) {

    processingEnabled = processing.enabled === true;
    processingOnAir = live;

    let [label, color] = PROCESSING_STATES[processing.state] ?? ["N/D", ""];

    if (processing.available === false) {
        label = "AUCUN PRESET";
    }

    setText("processing-status", label);

    const status = document.getElementById("processing-status");
    const dot = document.getElementById("processing-dot");

    for (const name of ["green", "yellow", "red"]) {
        status.classList.toggle(`${name}-text`, color === name);
        dot.classList.toggle(name, color === name);
    }

    const error = document.getElementById("processing-error");

    error.textContent = processing.error ?? "";
    error.hidden = !error.textContent;

    const button = document.getElementById("processing-toggle");

    button.textContent = processingEnabled ? "DÉSACTIVER" : "ACTIVER";
    button.disabled = processingRequestRunning || processing.available !== true || !hasRole("operator");
}


async function toggleProcessing() {

    const enabled = !processingEnabled;

    if (processingOnAir && !confirm(
        `${enabled ? "Activer" : "Désactiver"} le traitement pendant le direct ?\n\n`
        + "Le changement de son s'entendra à l'antenne."
    )) {
        return;
    }

    processingRequestRunning = true;
    document.getElementById("processing-toggle").disabled = true;

    try {

        const response = await fetch("/api/processing", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ enabled })
        });

        const result = await response.json();

        if (!response.ok) {
            throw new Error(result.message || result.error || `HTTP ${response.status}`);
        }

        if (result.saved === false) {
            alert("Réglage appliqué, mais il sera perdu au prochain redémarrage du service.");
        }

    } catch (error) {

        console.error("Erreur traitement :", error);
        alert(`Impossible de modifier le traitement.\n\n${error.message}`);

    } finally {

        processingRequestRunning = false;
        await updateDashboard();
    }
}

document.getElementById("processing-toggle").addEventListener("click", toggleProcessing);


/* =========================
   HORLOGE
   ========================= */

function updateClock() {

    const now =
        new Date();


    const clock =
        document.getElementById(
            "clock"
        );


    if (clock) {

        clock.textContent =
            now.toLocaleTimeString(
                "fr-FR",
                {
                    hour:
                        "2-digit",

                    minute:
                        "2-digit",

                    second:
                        "2-digit"
                }
            );
    }
}


/* =========================
   AZURACAST
   ========================= */

let nextShow = null;

function renderCountdown() {

    const target = document.getElementById("azuracast-next");

    if (!nextShow) {
        target.textContent = "aucune";
        return;
    }

    const left = Math.max(0, Math.round((nextShow.startsAt - Date.now()) / 1000));
    const days = Math.floor(left / 86400);
    const time = [left / 3600 % 24, left / 60 % 60, left % 60]
        .map((part) => String(Math.floor(part)).padStart(2, "0"))
        .join(":");

    target.textContent = `${nextShow.name}, dans ${days ? `${days} j ` : ""}${time}`;
}

async function updateAzuraCast() {

    try {
        const response = await fetch("/api/azuracast", { cache: "no-store" });
        const data = await response.json();

        document.getElementById("azuracast-card").hidden = !data.configured;
        document.getElementById("azuracast-listeners").textContent =
            data.available ? data.listeners : "indisponible";
        nextShow = data.next
            ? { name: data.next.name, startsAt: Date.now() + data.next.starts_in * 1000 }
            : null;
        renderCountdown();
    } catch (error) {
        console.error(error);
    }
}


/* =========================
   DÉMARRAGE
   ========================= */

updateClock();

setInterval(
    updateClock,
    1000
);


updateAudioMeters();

setInterval(
    updateAudioMeters,
    100
);


updateDashboard();

setInterval(
    updateDashboard,
    1000
);


updateAzuraCast();

setInterval(updateAzuraCast, 5000);

setInterval(renderCountdown, 1000);


/* ============================================================
   NAVIGATION
   ============================================================ */

const navigationButtons =
    document.querySelectorAll(
        ".nav-button"
    );

const pages =
    document.querySelectorAll(
        ".page"
    );


navigationButtons.forEach(
    (button) => {

        button.addEventListener(
            "click",
            () => {

                const pageId =
                    button.dataset.page;


                navigationButtons.forEach(
                    (item) => {

                        item.classList.remove(
                            "active"
                        );
                    }
                );


                pages.forEach(
                    (page) => {

                        page.classList.remove(
                            "active"
                        );
                    }
                );


                button.classList.add(
                    "active"
                );


                const targetPage =
                    document.getElementById(
                        pageId
                    );


                if (targetPage) {

                    targetPage.classList.add(
                        "active"
                    );
                }
            }
        );
    }
);


/* ============================================================
   ENREGISTREMENT MANUEL
   ============================================================ */

const recordingElements = {

    status:
        document.getElementById(
            "manual-recording-status"
        ),

    statusText:
        document.getElementById(
            "manual-recording-state-text"
        ),

    start:
        document.getElementById(
            "record-start"
        ),

    pause:
        document.getElementById(
            "record-pause"
        ),

    resume:
        document.getElementById(
            "record-resume"
        ),

    stop:
        document.getElementById(
            "record-stop"
        ),

    filename:
        document.getElementById(
            "recording-filename"
        ),

    format:
        document.getElementById(
            "recording-format"
        ),

    directory:
        document.getElementById(
            "recording-directory"
        ),

    directoryBrowse:
        document.getElementById(
            "recording-directory-browse"
        ),

    timer:
        document.getElementById(
            "recording-timer"
        ),

    duration:
        document.getElementById(
            "recording-duration"
        ),

    dropouts:
        document.getElementById(
            "recording-dropouts"
        ),

    size:
        document.getElementById(
            "recording-size"
        ),

    diskFree:
        document.getElementById(
            "recording-disk-free"
        ),

    currentFile:
        document.getElementById(
            "recording-current-file"
        ),

    errorMessage:
        document.getElementById(
            "recording-error-message"
        ),

    collisionModal:
        document.getElementById(
            "file-collision-modal"
        ),

    collisionFile:
        document.getElementById(
            "collision-file"
        ),

    collisionOverwrite:
        document.getElementById(
            "collision-overwrite"
        ),

    collisionCopy:
        document.getElementById(
            "collision-copy"
        ),

    collisionCancel:
        document.getElementById(
            "collision-cancel"
        )
};


let pendingRecordingRequest = null;


/* ============================================================
   FORMATAGE
   ============================================================ */

function formatRecordingDuration(
    seconds
) {

    seconds = Math.max(
        0,
        Math.floor(
            Number(seconds) || 0
        )
    );


    const hours =
        Math.floor(
            seconds / 3600
        );


    const minutes =
        Math.floor(
            (seconds % 3600) /
            60
        );


    const remainingSeconds =
        seconds % 60;


    return (
        String(hours)
            .padStart(
                2,
                "0"
            )
        +
        ":"
        +
        String(minutes)
            .padStart(
                2,
                "0"
            )
        +
        ":"
        +
        String(remainingSeconds)
            .padStart(
                2,
                "0"
            )
    );
}


function formatRecordingSize(
    bytes
) {

    bytes =
        Number(bytes) || 0;


    if (
        bytes >=
        1073741824
    ) {

        return (
            (
                bytes /
                1073741824
            ).toFixed(2)
            +
            " Go"
        );
    }


    if (
        bytes >=
        1048576
    ) {

        return (
            (
                bytes /
                1048576
            ).toFixed(1)
            +
            " Mo"
        );
    }


    if (
        bytes >=
        1024
    ) {

        return (
            (
                bytes /
                1024
            ).toFixed(1)
            +
            " Ko"
        );
    }


    return (
        bytes +
        " o"
    );
}


function getRecordingFilenameFromPath(
    path
) {

    if (!path) {

        return "Aucun";
    }


    return (
        path.split("/")
            .pop()
        ||
        path
    );
}


/* ============================================================
   ETAT VISUEL
   ============================================================ */

function setRecordingVisualState(
    status,
    reconnecting = false
) {

    const state =
        recordingElements.status;


    const text =
        recordingElements.statusText;


    if (
        !state ||
        !text
    ) {

        return;
    }


    state.classList.remove(
        "stopped",
        "recording",
        "paused"
    );


    switch (status) {

        case "recording":

            /*
             * Source perdue : le backend relance
             * la capture jusqu'à son retour.
             */

            state.classList.add(
                reconnecting
                    ? "paused"
                    : "recording"
            );


            text.textContent =
                reconnecting
                    ? "SOURCE PERDUE"
                    : "ENREGISTREMENT";

            break;


        case "paused":

            state.classList.add(
                "paused"
            );


            text.textContent =
                "EN PAUSE";

            break;


        case "finalizing":

            state.classList.add(
                "paused"
            );


            text.textContent =
                "FINALISATION";

            break;


        case "error":

            state.classList.add(
                "recording"
            );


            text.textContent =
                "ERREUR ENREGISTREMENT";

            break;


        default:

            state.classList.add(
                "stopped"
            );


            text.textContent =
                "PRÊT";

            break;
    }
}


/* ============================================================
   ACTIVATION DES COMMANDES
   ============================================================ */

function updateRecordingControls(
    status
) {

    const stopped =
        status === "stopped";


    const recording =
        status === "recording";


    const paused =
        status === "paused";


    const finalizing =
        status === "finalizing";


    const error =
        status === "error";


    const locked =
        !hasRole("operator");


    recordingElements.start.disabled =
        locked ||
        !stopped;


    recordingElements.pause.disabled =
        locked ||
        !recording;


    recordingElements.resume.disabled =
        locked ||
        !paused;


    /*
     * En cas d'erreur, STOP reste disponible.
     *
     * Cela permet de demander au backend de
     * finaliser les segments déjà enregistrés.
     */

    recordingElements.stop.disabled =
        locked ||
        (
            !recording &&
            !paused &&
            !error
        );


    /*
     * Les paramètres restent verrouillés tant
     * que la session n'est pas complètement
     * terminée.
     */

    const lockSettings =
        recording ||
        paused ||
        finalizing ||
        error;


    recordingElements.filename.disabled =
        lockSettings;


    recordingElements.format.disabled =
        lockSettings;


    document.getElementById("recording-sound").disabled =
        lockSettings;


    recordingElements.directory.disabled =
        lockSettings;


    recordingElements.directoryBrowse.disabled =
        locked ||
        lockSettings;
}


/* ============================================================
   AFFICHAGE ETAT
   ============================================================ */

function renderRecordingStatus(
    data
) {

    const status =
        data.status ||
        "stopped";


    setRecordingVisualState(
        status,
        Boolean(
            data.reconnecting
        )
    );


    updateRecordingControls(
        status
    );


    /*
     * Message de panne.
     */

    if (
        recordingElements.errorMessage
    ) {

        recordingElements
            .errorMessage
            .hidden =
            status !== "error";
    }


    /*
     * Durée.
     */

    const duration =
        Number(
            data.duration
        ) || 0;


    const formattedDuration =
        formatRecordingDuration(
            duration
        );


    recordingElements.timer.textContent =
        formattedDuration;


    recordingElements.duration.textContent =
        formattedDuration;


    /*
     * Coupures de la source pendant la session.
     */

    recordingElements.dropouts.textContent =
        Number(
            data.dropouts
        ) || 0;


    /*
     * Taille cumulée de tous les segments.
     */

    recordingElements.size.textContent =
        formatRecordingSize(
            data.total_size
        );


    /*
     * Espace disque disponible.
     */

    recordingElements.diskFree.textContent =
        data.disk_free !== null &&
        data.disk_free !== undefined

            ? formatRecordingSize(
                data.disk_free
            )

            : "--";


    /*
     * Fichier final.
     */

    recordingElements.currentFile.textContent =
        getRecordingFilenameFromPath(
            data.file
        );

    /*
     * Son enregistré : celui de la session en cours, sinon le choix du formulaire.
     */

    const sound = document.getElementById("recording-sound");

    if (sound.disabled) {
        sound.value = data.processed === true ? "processed" : "raw";
    }

    const source = sound.value === "processed" ? "ANTENNE (AVEC TRAITEMENT)" : "BRUT";

    setText("recording-source", data.status === "error" && data.error ? data.error : source);
}


/* ============================================================
   LECTURE ETAT API
   ============================================================ */

async function updateRecordingStatus() {

    try {

        const response =
            await fetch(
                "/api/recording/status",
                {
                    cache:
                        "no-store"
                }
            );


        if (!response.ok) {

            throw new Error(
                `HTTP ${response.status}`
            );
        }


        const data =
            await response.json();


        renderRecordingStatus(
            data
        );


    } catch (error) {

        console.error(
            "Erreur statut enregistrement :",
            error
        );
    }
}


/* ============================================================
   REQUETE START
   ============================================================ */

function buildRecordingRequest(
    collision = "error"
) {

    let filename =
        recordingElements
            .filename
            .value
            .trim();


    /*
     * Nom automatique si le champ est vide.
     */

    if (!filename) {

        const now =
            new Date();


        const pad =
            (value) =>
                String(value)
                    .padStart(
                        2,
                        "0"
                    );


        filename =
            "enregistrement_"
            +
            pad(
                now.getDate()
            )
            +
            pad(
                now.getMonth() + 1
            )
            +
            now.getFullYear()
            +
            "-"
            +
            pad(
                now.getHours()
            )
            +
            pad(
                now.getMinutes()
            )
            +
            pad(
                now.getSeconds()
            );


        recordingElements
            .filename
            .value =
            filename;
    }


    return {

        directory:
            recordingElements
                .directory
                .value
                .trim(),

        filename:
            filename,

        format:
            recordingElements
                .format
                .value,

        processed:
            document.getElementById("recording-sound").value === "processed",

        collision:
            collision
    };
}


async function startManualRecording(
    collision = "error"
) {

    const requestData =
        buildRecordingRequest(
            collision
        );


    pendingRecordingRequest =
        requestData;


    try {

        const response =
            await fetch(
                "/api/recording/start",
                {
                    method:
                        "POST",

                    headers: {
                        "Content-Type":
                            "application/json"
                    },

                    body:
                        JSON.stringify(
                            requestData
                        )
                }
            );


        const result =
            await response.json();


        /*
         * Collision de fichier.
         */

        if (
            response.status === 409 &&
            result.error === "file_exists"
        ) {

            recordingElements
                .collisionFile
                .textContent =
                result.file ||
                "--";


            recordingElements
                .collisionModal
                .hidden =
                false;


            return;
        }


        if (!response.ok) {

            throw new Error(
                result.message || result.error ||
                `HTTP ${response.status}`
            );
        }


        recordingElements
            .collisionModal
            .hidden =
            true;


        pendingRecordingRequest =
            null;


        await updateRecordingStatus();


    } catch (error) {

        console.error(
            "Erreur démarrage enregistrement :",
            error
        );


        alert(
            "Impossible de démarrer l'enregistrement.\n\n"
            +
            error.message
        );
    }
}


/* ============================================================
   PAUSE
   ============================================================ */

async function pauseManualRecording() {

    try {

        const response =
            await fetch(
                "/api/recording/pause",
                {
                    method:
                        "POST",

                    headers: {
                        "Content-Type":
                            "application/json"
                    },

                    body:
                        "{}"
                }
            );


        const result =
            await response.json();


        if (!response.ok) {

            throw new Error(
                result.message || result.error ||
                `HTTP ${response.status}`
            );
        }


        await updateRecordingStatus();


    } catch (error) {

        console.error(
            "Erreur pause :",
            error
        );


        alert(
            "Impossible de mettre l'enregistrement en pause."
        );
    }
}


/* ============================================================
   REPRISE
   ============================================================ */

async function resumeManualRecording() {

    try {

        const response =
            await fetch(
                "/api/recording/resume",
                {
                    method:
                        "POST",

                    headers: {
                        "Content-Type":
                            "application/json"
                    },

                    body:
                        "{}"
                }
            );


        const result =
            await response.json();


        if (!response.ok) {

            throw new Error(
                result.message || result.error ||
                `HTTP ${response.status}`
            );
        }


        await updateRecordingStatus();


    } catch (error) {

        console.error(
            "Erreur reprise :",
            error
        );


        alert(
            "Impossible de reprendre l'enregistrement."
        );
    }
}


/* ============================================================
   STOP
   ============================================================ */

async function stopManualRecording() {

    try {

        /*
         * On affiche immédiatement la finalisation.
         */

        setRecordingVisualState(
            "finalizing"
        );


        updateRecordingControls(
            "finalizing"
        );


        const response =
            await fetch(
                "/api/recording/stop",
                {
                    method:
                        "POST",

                    headers: {
                        "Content-Type":
                            "application/json"
                    },

                    body:
                        "{}"
                }
            );


        const result =
            await response.json();


        if (!response.ok) {

            throw new Error(
                result.message || result.error ||
                `HTTP ${response.status}`
            );
        }


        await updateRecordingStatus();


    } catch (error) {

        console.error(
            "Erreur arrêt :",
            error
        );


        alert(
            "Erreur pendant la finalisation de l'enregistrement.\n\n"
            +
            error.message
        );


        /*
         * Important :
         *
         * si la finalisation a échoué, le backend
         * reste en état error. On recharge donc son
         * véritable état afin de réactiver STOP et
         * d'afficher le message d'incident.
         */

        await updateRecordingStatus();
    }
}


/* ============================================================
   COLLISION
   ============================================================ */

recordingElements
    .collisionOverwrite
    .addEventListener(
        "click",
        async () => {

            recordingElements
                .collisionModal
                .hidden =
                true;


            await startManualRecording(
                "overwrite"
            );
        }
    );


recordingElements
    .collisionCopy
    .addEventListener(
        "click",
        async () => {

            recordingElements
                .collisionModal
                .hidden =
                true;


            await startManualRecording(
                "copy"
            );
        }
    );


recordingElements
    .collisionCancel
    .addEventListener(
        "click",
        () => {

            recordingElements
                .collisionModal
                .hidden =
                true;


            pendingRecordingRequest =
                null;
        }
    );


/* ============================================================
   CHOIX DU DOSSIER
   ============================================================ */

/*
 * Le dashboard est consulté depuis un navigateur,
 * souvent sur un autre poste que l'encodeur :
 * on parcourt donc les dossiers du serveur via
 * l'API plutôt qu'avec l'explorateur du poste.
 */

const directoryPicker = {

    modal:
        document.getElementById(
            "directory-picker-modal"
        ),

    shortcuts:
        document.getElementById(
            "directory-picker-shortcuts"
        ),

    path:
        document.getElementById(
            "directory-picker-path"
        ),

    list:
        document.getElementById(
            "directory-picker-list"
        ),

    error:
        document.getElementById(
            "directory-picker-error"
        ),

    up:
        document.getElementById(
            "directory-picker-up"
        ),

    create:
        document.getElementById(
            "directory-picker-new"
        ),

    cancel:
        document.getElementById(
            "directory-picker-cancel"
        ),

    select:
        document.getElementById(
            "directory-picker-select"
        ),

    currentPath:
        null,

    parentPath:
        null
};


function showDirectoryPickerError(
    message
) {

    directoryPicker.error.textContent =
        message || "";

    directoryPicker.error.hidden =
        !message;
}


function renderDirectoryShortcuts(
    shortcuts
) {

    directoryPicker.shortcuts.replaceChildren();


    (shortcuts || []).forEach(
        (shortcut) => {

            const button =
                document.createElement(
                    "button"
                );

            button.type =
                "button";

            button.className =
                "directory-picker-shortcut";

            button.textContent =
                shortcut.label;

            button.title =
                shortcut.path;

            button.addEventListener(
                "click",
                () => loadDirectory(
                    shortcut.path
                )
            );

            directoryPicker.shortcuts.appendChild(
                button
            );
        }
    );
}


function renderDirectoryList(
    directories
) {

    directoryPicker.list.replaceChildren();


    if (!directories.length) {

        const empty =
            document.createElement(
                "li"
            );

        empty.className =
            "directory-picker-empty";

        empty.textContent =
            "Aucun sous-dossier";

        directoryPicker.list.appendChild(
            empty
        );

        return;
    }


    directories.forEach(
        (directory) => {

            const item =
                document.createElement(
                    "li"
                );

            item.textContent =
                directory.name;

            item.title =
                directory.path;

            item.addEventListener(
                "click",
                () => loadDirectory(
                    directory.path
                )
            );

            directoryPicker.list.appendChild(
                item
            );
        }
    );
}


async function loadDirectory(
    path
) {

    showDirectoryPickerError(
        ""
    );


    try {

        const response =
            await fetch(
                "/api/filesystem/directories?path="
                +
                encodeURIComponent(
                    path || ""
                )
            );


        const result =
            await response.json();


        if (!response.ok) {

            showDirectoryPickerError(
                result.error === "permission_denied"
                    ? "Accès refusé à ce dossier."
                    : "Impossible de lire ce dossier."
            );

            return;
        }


        directoryPicker.currentPath =
            result.path;

        directoryPicker.parentPath =
            result.parent;


        directoryPicker.path.textContent =
            result.path;

        directoryPicker.up.disabled =
            !result.parent;


        renderDirectoryShortcuts(
            result.shortcuts
        );

        renderDirectoryList(
            result.directories
        );


        if (!result.writable) {

            showDirectoryPickerError(
                "Attention : ce dossier n'est pas accessible en écriture."
            );
        }


    } catch (error) {

        console.error(
            "Erreur lecture dossier :",
            error
        );

        showDirectoryPickerError(
            "Impossible de contacter l'encodeur."
        );
    }
}


function openDirectoryPicker() {

    directoryPicker.modal.hidden =
        false;


    loadDirectory(
        recordingElements
            .directory
            .value
            .trim()
    );
}


function closeDirectoryPicker() {

    directoryPicker.modal.hidden =
        true;
}


async function createDirectoryInPicker() {

    const name =
        prompt(
            "Nom du nouveau dossier :"
        );


    if (
        name === null ||
        !name.trim()
    ) {
        return;
    }


    try {

        const response =
            await fetch(
                "/api/filesystem/directories",
                {
                    method:
                        "POST",

                    headers: {
                        "Content-Type":
                            "application/json"
                    },

                    body:
                        JSON.stringify({
                            parent:
                                directoryPicker.currentPath,

                            name:
                                name.trim()
                        })
                }
            );


        const result =
            await response.json();


        if (!response.ok) {

            const messages = {
                invalid_name:
                    "Nom de dossier invalide.",

                already_exists:
                    "Un dossier portant ce nom existe déjà.",

                permission_denied:
                    "Accès refusé : impossible de créer le dossier ici."
            };

            showDirectoryPickerError(
                messages[result.error] ||
                "Impossible de créer le dossier."
            );

            return;
        }


        await loadDirectory(
            result.path
        );


    } catch (error) {

        console.error(
            "Erreur création dossier :",
            error
        );

        showDirectoryPickerError(
            "Impossible de contacter l'encodeur."
        );
    }
}


recordingElements
    .directoryBrowse
    .addEventListener(
        "click",
        openDirectoryPicker
    );


directoryPicker
    .up
    .addEventListener(
        "click",
        () => {

            if (directoryPicker.parentPath) {

                loadDirectory(
                    directoryPicker.parentPath
                );
            }
        }
    );


directoryPicker
    .create
    .addEventListener(
        "click",
        createDirectoryInPicker
    );


directoryPicker
    .cancel
    .addEventListener(
        "click",
        closeDirectoryPicker
    );


directoryPicker
    .select
    .addEventListener(
        "click",
        () => {

            if (directoryPicker.currentPath) {

                recordingElements
                    .directory
                    .value =
                    directoryPicker.currentPath;
            }


            closeDirectoryPicker();
        }
    );


document.addEventListener(
    "keydown",
    (event) => {

        if (
            event.key === "Escape" &&
            !directoryPicker.modal.hidden
        ) {
            closeDirectoryPicker();
        }
    }
);


/* ============================================================
   BOUTONS
   ============================================================ */

recordingElements
    .start
    .addEventListener(
        "click",
        () => {

            startManualRecording(
                "error"
            );
        }
    );


recordingElements
    .pause
    .addEventListener(
        "click",
        pauseManualRecording
    );


recordingElements
    .resume
    .addEventListener(
        "click",
        resumeManualRecording
    );


recordingElements
    .stop
    .addEventListener(
        "click",
        stopManualRecording
    );


/* ============================================================
   INITIALISATION ENREGISTREMENT
   ============================================================ */

updateRecordingStatus();


setInterval(
    updateRecordingStatus,
    500
);


/* ============================================================
   WAVEFORM TEMPS RÉEL
   ============================================================ */

const waveformCanvas =
    document.getElementById(
        "recording-waveform"
    );


const waveformContext =
    waveformCanvas
        ?.getContext(
            "2d"
        );


let waveformRequestRunning =
    false;


/* ------------------------------------------------------------
   Redimensionnement Canvas
   ------------------------------------------------------------ */

function resizeWaveformCanvas() {

    if (!waveformCanvas) {

        return;
    }


    const rect =
        waveformCanvas
            .getBoundingClientRect();


    const ratio =
        window.devicePixelRatio ||
        1;


    const width =
        Math.max(
            1,
            Math.round(
                rect.width *
                ratio
            )
        );


    const height =
        Math.max(
            1,
            Math.round(
                rect.height *
                ratio
            )
        );


    if (
        waveformCanvas.width !== width ||
        waveformCanvas.height !== height
    ) {

        waveformCanvas.width =
            width;


        waveformCanvas.height =
            height;
    }
}


/* ------------------------------------------------------------
   Conversion amplitude -> hauteur graphique
   ------------------------------------------------------------ */

function waveformAmplitude(
    value
) {

    value =
        Math.abs(
            Number(value) || 0
        );


    /*
     * Gain purement visuel.
     *
     * Aucun impact sur le signal audio enregistré.
     */

    const visualGain =
        2.5;


    return Math.min(
        1,
        Math.sqrt(
            value
        ) *
        visualGain
    );
}


/* ------------------------------------------------------------
   Dessin
   ------------------------------------------------------------ */

function drawWaveform(
    points,
    sourceAvailable
) {

    if (
        !waveformCanvas ||
        !waveformContext
    ) {

        return;
    }


    resizeWaveformCanvas();


    const width =
        waveformCanvas.width;


    const height =
        waveformCanvas.height;


    waveformContext.clearRect(
        0,
        0,
        width,
        height
    );


    if (
        !sourceAvailable ||
        !Array.isArray(
            points
        ) ||
        points.length === 0
    ) {

        return;
    }


    const ratio =
        window.devicePixelRatio ||
        1;


    /*
     * Deux zones :
     *
     *       LEFT
     * -----------------
     *
     * -----------------
     *       RIGHT
     */

    const leftCenter =
        height *
        0.25;


    const rightCenter =
        height *
        0.75;


    const channelHeight =
        height *
        0.22;


    /*
     * Séparation L / R
     */

    waveformContext.beginPath();


    waveformContext.moveTo(
        0,
        height / 2
    );


    waveformContext.lineTo(
        width,
        height / 2
    );


    waveformContext.strokeStyle =
        "rgba(255, 255, 255, 0.08)";


    waveformContext.lineWidth =
        ratio;


    waveformContext.stroke();


    /*
     * Labels.
     */

    waveformContext.font =
        `${10 * ratio}px Consolas`;


    waveformContext.fillStyle =
        "rgba(255, 255, 255, 0.30)";


    waveformContext.fillText(
        "L",
        8 * ratio,
        16 * ratio
    );


    waveformContext.fillText(
        "R",
        8 * ratio,
        (height / 2) +
        (16 * ratio)
    );


    /*
     * Largeur disponible par point.
     */

    const pointWidth =
        width /
        Math.max(
            points.length,
            1
        );


    /*
     * Couleur du thème.
     */

    const style =
        getComputedStyle(
            document.documentElement
        );


    const waveformColor =
        style
            .getPropertyValue(
                "--green"
            )
            .trim()
        ||
        "#35d07f";


    waveformContext.strokeStyle =
        waveformColor;


    waveformContext.lineWidth =
        Math.max(
            ratio,
            1
        );


    /*
     * Canal gauche.
     */

    waveformContext.beginPath();


    points.forEach(
        (
            point,
            index
        ) => {

            const x =
                index *
                pointWidth;


            const amplitude =
                waveformAmplitude(
                    point.left
                );


            const y =
                amplitude *
                channelHeight;


            waveformContext.moveTo(
                x,
                leftCenter - y
            );


            waveformContext.lineTo(
                x,
                leftCenter + y
            );
        }
    );


    waveformContext.stroke();


    /*
     * Canal droit.
     */

    waveformContext.beginPath();


    points.forEach(
        (
            point,
            index
        ) => {

            const x =
                index *
                pointWidth;


            const amplitude =
                waveformAmplitude(
                    point.right
                );


            const y =
                amplitude *
                channelHeight;


            waveformContext.moveTo(
                x,
                rightCenter - y
            );


            waveformContext.lineTo(
                x,
                rightCenter + y
            );
        }
    );


    waveformContext.stroke();
}


/* ------------------------------------------------------------
   Lecture API
   ------------------------------------------------------------ */

async function updateWaveform() {

    /*
     * On ne lance pas une nouvelle requête si
     * la précédente n'est pas terminée.
     */

    if (
        waveformRequestRunning
    ) {

        return;
    }


    /*
     * Pas besoin de solliciter le NUC si
     * l'onglet Enregistrement n'est pas visible.
     */

    const recordingPage =
        document.getElementById(
            "recording-page"
        );


    if (
        !recordingPage ||
        !recordingPage
            .classList
            .contains(
                "active"
            )
    ) {

        return;
    }


    waveformRequestRunning =
        true;


    try {

        const response =
            await fetch(
                "/api/audio/waveform",
                {
                    cache:
                        "no-store"
                }
            );


        if (!response.ok) {

            throw new Error(
                `HTTP ${response.status}`
            );
        }


        const data =
            await response.json();


        drawWaveform(
            data.points,
            data.source_available
        );


    } catch (error) {

        console.error(
            "Erreur waveform :",
            error
        );


    } finally {

        waveformRequestRunning =
            false;
    }
}


/* ------------------------------------------------------------
   Rafraîchissement
   ------------------------------------------------------------ */

/*
 * 100 ms = 10 images/seconde.
 *
 * Suffisant pour une visualisation audio fluide,
 * tout en restant très raisonnable pour le J4025.
 */

setInterval(
    updateWaveform,
    100
);


/* ------------------------------------------------------------
   Resize navigateur
   ------------------------------------------------------------ */

window.addEventListener(
    "resize",
    () => {

        resizeWaveformCanvas();
    }
);