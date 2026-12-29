const LEVELS = ["ללא סינון תמונות", "מחמירה", "מתונה", "בסיסית"];
const VIDEO = { filter: "מסוננים", allow: "פתוחים", block: "חסומים" };
const YOUTUBE = { filtered: "רק ערוצים מאושרים", block: "חסום" };
const WEB = { "": "כל האתרים (חוץ מאתרים אסורים)", essential: "אתרים חיוניים", clean: "אתרים נקיים", shopping: "נקיים וקניות" };

function row(name, value) {
  const dt = document.createElement("dt");
  const dd = document.createElement("dd");
  dt.textContent = name;
  dd.textContent = value;
  document.getElementById("rows").append(dt, dd);
}

const status = await chrome.runtime.sendMessage({ type: "fp:status" }).catch(() => null);
const { config, desk } = status ?? {};
document.getElementById("state").textContent = !config ? "FilterPhone נטען" : config.paused ? "הסינון מושהה" : "הסינון פעיל";
if (config) {
  row("תמונות", config.images === "hide" ? "לא מוצגות" : `סינון ברמה ${LEVELS[config.level] ?? config.level}`);
  row("סרטונים", VIDEO[config.video] ?? config.video);
  row("אתרים", WEB[config.web] ?? config.web);
  if (YOUTUBE[config.youtube]) {
    row("יוטיוב", YOUTUBE[config.youtube]);
  }
}
if (desk) {
  row("בדיקת תמונות", desk.serverOk ? "מול שרת FilterPhone" : "במחשב הזה");
  row("נבדקו מאז שכרום נפתח", String(desk.server + desk.local));
  const n = desk.server || desk.local;
  if (n) {
    row("זמן ממוצע לתמונה", `${Math.round((desk.server ? desk.serverMs : desk.localMs) / n)} אלפיות שנייה`);
  }
}
document.getElementById("note").textContent = `גרסה ${status?.version ?? ""}. ההגדרות נקבעות על ידי מנהל הסינון.`;
