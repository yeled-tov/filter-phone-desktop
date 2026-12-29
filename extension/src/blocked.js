const params = new URLSearchParams(location.hash.slice(1));
const $ = (id) => document.getElementById(id);
const why = params.get("why");
const url = /^https?:\/\//.test(params.get("url") ?? "") ? params.get("url") : "";
const host = url ? new URL(url).hostname : "";

const TEXTS = {
  site: ["האתר לא פתוח במחשב הזה", "רמת הגלישה שנקבעה למחשב לא כוללת את האתר הזה."],
  shorts: ["הסרטונים הקצרים חסומים", "Shorts ביוטיוב כבויים במחשב הזה. שאר יוטיוב פתוח."],
  images: ["חיפוש התמונות חסום", "חיפוש התמונות של Google כבוי במחשב הזה. חיפוש רגיל פתוח."],
  youtube: ["הערוץ לא מאושר", "ביוטיוב המסונן נפתחים רק ערוצים מאושרים. אפשר לבקש להוסיף את הערוץ."],
  "youtube-off": ["יוטיוב חסום במחשב הזה", "כך נקבע בהגדרות הסינון של המחשב."],
  offline: ["אין כרגע תשובה מ-FilterPhone", "אי אפשר לבדוק אם האתר פתוח. כדאי לבדוק את החיבור לאינטרנט ולנסות שוב."],
};
const [title, text] = TEXTS[why] ?? TEXTS.site;
document.title = title;
$("title").textContent = title;
$("text").textContent = why === "site" && params.get("reason") ? params.get("reason") : text;
const channel = why === "youtube" ? params.get("channel") : "";
$("host").textContent = channel ? params.get("name") : why === "site" || why === "offline" ? host : "";
$("host").dir = channel ? "auto" : "ltr";
$("ask").hidden = !((why === "site" && params.get("ask") === "1" && host) || channel);
if (channel) {
  $("send").textContent = "בקשה להוסיף את הערוץ";
  $("note").placeholder = "מה יש בערוץ הזה? (לא חובה)";
}
$("again").hidden = !url || ["shorts", "images", "youtube-off"].includes(why);
$("channels").hidden = why !== "youtube";
$("channels").onclick = () => location.assign("channels.html");
$("again").onclick = () => location.replace(url);
$("back").onclick = () => (history.length > 2 ? history.go(-2) : location.replace("https://www.google.com/"));

const RESULTS = {
  allowed: "האתר נפתח. אפשר להיכנס.",
  pending: "הבקשה נשלחה. האתר ייפתח כאן אחרי אישור המנהל.",
  not_in_level: "האתר הזה לא נכלל ברמת הגלישה של המחשב. הבקשה לא נשלחה.",
  blocked: "האתר הזה חסום ואי אפשר לבקש לפתוח אותו.",
  sent: "הבקשה נשלחה. אם הערוץ יאושר, הוא ייפתח כאן לבד.",
  offline: "הבקשה לא נשלחה: אין תשובה מהשרת. כדאי לנסות שוב בעוד רגע.",
};

$("ask").onsubmit = async (event) => {
  event.preventDefault();
  $("send").disabled = true;
  $("result").textContent = "שולח…";
  const note = $("note").value.trim();
  const message = channel ? { type: "fp:channel-request", channel, name: params.get("name") ?? "", note } : { type: "fp:request", host, note };
  const answer = await chrome.runtime.sendMessage(message).catch(() => null);
  const result = answer?.result ?? "offline";
  $("result").textContent = answer?.message || RESULTS[result] || RESULTS.pending;
  if (result === "allowed") {
    setTimeout(() => location.replace(url), 900);
  }
  $("send").disabled = result !== "offline";
};
