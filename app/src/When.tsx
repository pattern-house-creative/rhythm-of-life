import { fullWhen, machineWhen, shortWhen } from "./timeLabel";
import type { WhenInput } from "./timeLabel";

// A time as a card shows it (timeLabel.ts): the short words, with the whole time, its zone and
// its precision in the tooltip. A tile opens its panel, whose foot gives the whole time too, so a
// phone reaches it with a tap.
export function When({
  at,
  calendarDate,
  timeZone,
  verb = "",
  now,
  className,
}: WhenInput & {
  // What happened then ("observed"), for the tooltip.
  verb?: string;
  now?: number;
  className?: string;
}) {
  const input = { at, calendarDate, timeZone };
  return (
    <time
      className={className ? `when ${className}` : "when"}
      dateTime={machineWhen(input)}
      title={fullWhen(input, verb)}
    >
      {shortWhen(input, now)}
    </time>
  );
}
