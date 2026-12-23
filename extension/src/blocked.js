const params = new URLSearchParams(location.hash.slice(1));
const $ = (id) => document.getElementById(id);
const why = params.get("why");
const url = /^https?:\/\//.test(params.get("url") ?? "") ? params.get("url") : "";
const host = url ? new URL(url).hostname : "";

const TEXTS = {
  site: ["האתר לא פתוח במחשב הזה", "רמת הגלישה שנקבעה למחשב לא כוללת את האתר הזה."],
  shorts: ["הסרטונים הקצרים חסומים", "Shorts ביוטיוב כבויים במחשב הזה. שאר יוטיוב פתוח."],
  images: ["חיפוש התמונות חסום", "חיפוש התמונות של Google כבוי במחשב הזה. חיפוש רגיל פתוח."],
  offline: ["אין כרגע תשובה מ-FilterPhone", "אי אפשר לבדוק אם האתר פתוח. כדאי לבדוק את החיבור לאינטרנט ולנסות שוב."],
};
const [title, text] = TEXTS[why] ?? TEXTS.site;
document.title = title;
$("title").textContent = title;
$("text").textContent = why === "site" && params.get("reason") ? params.get("reason") : text;
$("host").textContent = why === "site" || why === "offline" ? host : "";
$("ask").hidden = !(why === "site" && params.get("ask") === "1" && host);
$("again").hidden = !url || why === "shorts" || why === "images";
$("again").onclick = () => location.replace(url);
$("back").onclick = () => (history.length > 2 ? history.go(-2) : location.replace("https://www.google.com/"));

const RESULTS = {
  allowed: "האתר נפתח. אפשר להיכנס.",
  pending: "הבקשה נשלחה. האתר ייפתח כאן אחרי אישור המנהל.",
  not_in_level: "האתר הזה לא נכלל ברמת הגלישה של המחשב. הבקשה לא נשלחה.",
  blocked: "האתר הזה חסום ואי אפשר לבקש לפתוח אותו.",
  offline: "הבקשה לא נשלחה: אין תשובה מהשרת. כדאי לנסות שוב בעוד רגע.",
};

$("ask").onsubmit = async (event) => {
  event.preventDefault();
  $("send").disabled = true;
  $("result").textContent = "שולח…";
  const answer = await chrome.runtime.sendMessage({ type: "fp:request", host, note: $("note").value.trim() }).catch(() => null);
  const result = answer?.result ?? "offline";
  $("result").textContent = answer?.message || RESULTS[result] || RESULTS.pending;
  if (result === "allowed") {
    setTimeout(() => location.replace(url), 900);
  }
  $("send").disabled = result !== "offline";
};
