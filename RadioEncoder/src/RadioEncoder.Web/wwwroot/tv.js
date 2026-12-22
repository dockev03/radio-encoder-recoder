// Écran TV : lecture seule, uniquement des GET.
const ALERT_LABELS = {
    silence: "BLANC EN ENTRÉE",
    left_lost: "CANAL GAUCHE PERDU",
    right_lost: "CANAL DROIT PERDU",
    phase_inverted: "OPPOSITION DE PHASE",
    backup_active: "FICHIER DE SECOURS À L'ANTENNE",
    standby_active: "PC DE SECOURS À L'ANTENNE"
};

const RECORDING_STATES = {
    stopped: "PAS D'ENREGISTREMENT",
    recording: "● ENREGISTREMENT",
    paused: "EN PAUSE",
    finalizing: "FINALISATION",
    error: "ENREGISTREMENT EN ERREUR"
};

let systemAlerts = [];
let audioAlerts = [];
let nextShow = null;

const element = (id) => document.getElementById(id);

function setText(id, value) {
    // Réécrire un texte identique le ferait relire par les lecteurs d'écran.
    if (element(id).textContent !== value) {
        element(id).textContent = value;
    }
}

function renderBanner() {
    const alerts = [...systemAlerts, ...audioAlerts];
    setText("tv-alerts", alerts.join(" · "));
    element("tv-alerts").hidden = alerts.length === 0;
}

async function getJson(path) {
    const response = await fetch(path, { cache: "no-store", signal: AbortSignal.timeout(5000) });
    if (!response.ok) {
        throw new Error(`HTTP ${response.status}`);
    }
    return response.json();
}

// Une nouvelle lecture n'est lancée qu'après la fin de la précédente.
function poll(read, delay) {
    const run = async () => {
        await read();
        setTimeout(run, delay);
    };
    run();
}

function renderMeter(channel, db) {
    const percent = db == null ? 0 : (Math.min(0, Math.max(-60, db)) + 60) / 60 * 100;
    element(`meter-${channel}`).style.width = `${percent}%`;
    setText(`${channel}-db`, db == null ? "--" : `${Math.max(db, -60).toFixed(1)} dB`);
}

async function readAudio() {
    let audio = {};
    try {
        audio = await getJson("/api/audio");
    } catch (error) {
        // La panne est signalée par readStatus.
    }

    const alerts = audio.alerts ?? {};
    const available = audio.source_available === true;
    renderMeter("left", available ? audio.left_db : null);
    renderMeter("right", available ? audio.right_db : null);
    element("left-sat").classList.toggle("active", alerts.left_clipping === true);
    element("right-sat").classList.toggle("active", alerts.right_clipping === true);
    setText("lufs-short-term", audio.short_term_lufs?.toFixed(1) ?? "--");
    audioAlerts = Object.keys(ALERT_LABELS).filter((key) => alerts[key] === true).map((key) => ALERT_LABELS[key]);
    renderBanner();
}

async function readStatus() {
    let status = {};
    let recording = {};
    try {
        status = await getJson("/api/status");
        systemAlerts = status.service !== true ? ["SERVICE INJOIGNABLE"]
            : status.capture?.state !== "running" ? ["SOURCE AUDIO ABSENTE"]
            : [];
        if (status.service === true) {
            recording = await getJson("/api/recording/status");
        }
    } catch (error) {
        systemAlerts = ["DASHBOARD INJOIGNABLE"];
    }

    const live = status.stream?.state === "live";
    element("on-air").classList.toggle("live", live);
    setText("on-air", live ? "À L'ANTENNE" : "HORS ANTENNE");

    const state = recording.status;
    element("recording").classList.toggle("active", state === "recording" || state === "error");
    setText("recording-state", RECORDING_STATES[state] ?? "--");
    setText("recording-duration", state === "recording" || state === "paused"
        ? new Date(recording.duration * 1000).toISOString().slice(11, 19)
        : "");

    const title = status.titles?.[0];
    setText("title", title ? [title.artist, title.title].filter(Boolean).join(" - ") : "--");
    renderBanner();
}

function renderClock() {
    setText("clock", new Date().toLocaleTimeString("fr-FR"));

    if (!nextShow) {
        setText("next", "aucune");
        return;
    }

    const left = Math.max(0, Math.round((nextShow.startsAt - Date.now()) / 1000));
    const days = Math.floor(left / 86400);
    const time = new Date(left % 86400 * 1000).toISOString().slice(11, 19);
    setText("next", `${nextShow.name}, dans ${days ? `${days} j ` : ""}${time}`);
}

async function readAzuraCast() {
    try {
        const data = await getJson("/api/azuracast");
        element("next-show").hidden = !data.configured;
        nextShow = data.next
            ? { name: data.next.name, startsAt: Date.now() + data.next.starts_in * 1000 }
            : null;
    } catch (error) {
        console.error(error);
    }
}

poll(readAudio, 100);
poll(readStatus, 1000);
poll(readAzuraCast, 5000);
poll(renderClock, 1000);
