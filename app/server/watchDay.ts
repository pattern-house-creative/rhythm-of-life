import { dayIn } from "../src/timeLabel.js";

// The watch may travel. Expire a cached "today" at the source zone's next day,
// including 23- and 25-hour days, without assuming the watch and server agree.
export function watchDay(now: number, zone: string) {
  const day = dayIn(now, zone);
  let low = Math.floor(now / 1000),
    high = low + 27 * 3600;
  while (high - low > 1) {
    const mid = Math.floor((low + high) / 2);
    if (dayIn(mid * 1000, zone) === day) low = mid;
    else high = mid;
  }
  return { day, expires: high, checked: Math.floor(now / 1000) };
}

export function wristText(text: string, length: number) {
  const line = text.replace(/[\p{Cc}\s]+/gu, " ").trim();
  return Array.from(line).length <= length
    ? line
    : Array.from(line)
        .slice(0, length - 1)
        .join("")
        .trimEnd() + "…";
}
