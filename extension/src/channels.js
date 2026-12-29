// The approved YouTube channels of this computer, by subject, and a request for one that is missing.

const $ = (id) => document.getElementById(id);
const GROUPS = [
  ["תורה", ["torah", "torah_study"]], ["מוזיקה", ["music"]], ["ילדים", ["kids"]], ["לימוד והעשרה", ["education"]],
  ["עשה זאת בעצמך", ["diy"]], ["בישול", ["cooking"]], ["חדשות", ["news"]], ["אירועים", ["events"]], ["עוד ערוצים", []],
];
const known = new Set(GROUPS.flatMap(([, ids]) => ids));

const make = (tag, text = "", className = "") => Object.assign(document.createElement(tag), { textContent: text, className });

function card(channel) {
  const link = make("a");
  link.href = `https://www.youtube.com/channel/${channel.id}`;
  const name = make("span", channel.name || channel.handle || channel.id);
  name.dir = "auto";
  if (channel.audio) {
    name.append(make("small", "להאזנה בלבד, בלי תמונה"));
  }
  link.append(make("span", [...(channel.name || channel.handle || "?")][0], "letter"), name);
  const item = make("li");
  item.append(link);
  return item;
}

function draw(channels, words) {
  const wanted = words.trim().toLowerCase();
  const hits = channels.filter((c) => !wanted || `${c.name} ${c.handle}`.toLowerCase().includes(wanted));
  $("groups").replaceChildren(...GROUPS.flatMap(([title, ids]) => {
    const own = hits.filter((c) => (ids.length ? ids.includes(c.category) : !known.has(c.category)));
    if (own.length === 0) {
      return [];
    }
    const head = make("h2", `${title} `);
    head.append(make("small", String(own.length)));
    const list = make("ul");
    list.append(...own.map(card));
    return [head, list];
  }));
  $("count").textContent = channels.length === 0 ? "אין כרגע ערוצים מאושרים."
    : hits.length === 0 ? "לא נמצא ערוץ כזה. אפשר לבקש אותו למטה." : wanted ? `נמצאו ${hits.length} ערוצים` : `${channels.length} ערוצים פתוחים ביוטיוב במחשב הזה.`;
}

const answer = await chrome.runtime.sendMessage({ type: "fp:youtube" }).catch(() => null);
if (answer?.channels) {
  draw(answer.channels, "");
  $("find").oninput = () => draw(answer.channels, $("find").value);
} else {
  $("find").hidden = true;
  $("count").textContent = "הרשימה לא זמינה כרגע. כדאי לבדוק את החיבור לאינטרנט ולרענן.";
}

$("ask").onsubmit = async (event) => {
  event.preventDefault();
  $("send").disabled = true;
  $("result").textContent = "שולח…";
  const reply = await chrome.runtime.sendMessage({ type: "fp:channel-request", name: $("name").value.trim(), note: $("note").value.trim() }).catch(() => null);
  $("result").textContent = reply?.message ?? (reply?.result === "sent" ? "הבקשה נשלחה." : "הבקשה לא נשלחה: אין תשובה מהשרת. כדאי לנסות שוב בעוד רגע.");
  $("send").disabled = false;
};
