//! When a `schedule` connector runs: `every` is a duration (`5m`, `1h`) or a cron expression in
//! local time (`0 9 * * 1-5`, `*/15 8-18 * * *`, `@daily`).
//!
//! Cron has the five usual fields: minute (0-59), hour (0-23), day of month (1-31), month (1-12 or
//! `jan`-`dec`), and day of week (0-7, 0 and 7 are Sunday, or `sun`-`sat`). Each takes `*`, a number,
//! a range `a-b`, a step `*/n` or `a-b/n`, and lists of those, `1,15,30`. When both day fields are
//! restricted, a day matching either runs, as in every cron. `@hourly`, `@daily` (`@midnight`),
//! `@weekly`, `@monthly`, and `@yearly` (`@annually`) stand for the usual lines.

use super::manifest::parse_duration;

/// How often or when a connector runs.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Schedule {
    Every(u64),
    Cron(Cron),
}

/// The clock fields cron matches on, in local time.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Fields {
    pub minute: u32,
    pub hour: u32,
    pub day: u32,
    /// 1 to 12.
    pub month: u32,
    /// 0 is Sunday.
    pub weekday: u32,
}

/// Searching further than this for a time finds none (a Feb 29 line still fires within it).
const HORIZON_SECONDS: i64 = 5 * 366 * 86_400;

impl Schedule {
    /// A duration or a cron line; the error says what's wrong, for the person who typed it.
    pub fn parse(text: &str) -> Result<Schedule, String> {
        let text = text.trim();
        if let Some(seconds) = parse_duration(text) {
            return Ok(Schedule::Every(seconds));
        }
        if text.starts_with('@') || text.split_whitespace().count() == 5 {
            let cron = Cron::parse(text)?;
            if cron.next_after(0, utc_fields).is_none() && cron.next_after(now_seconds(), local_fields).is_none() {
                return Err(format!("'{text}' never comes round"));
            }
            return Ok(Schedule::Cron(cron));
        }
        Err(format!("'{text}' is neither a duration like 5m or 1h nor a cron line like \"0 9 * * 1-5\""))
    }

    pub fn is_cron(&self) -> bool {
        matches!(self, Schedule::Cron(_))
    }

    /// The shortest wait between two runs, in seconds: how often it can run at most.
    pub fn shortest_gap(&self) -> u64 {
        match self {
            Schedule::Every(seconds) => *seconds,
            Schedule::Cron(cron) => cron.shortest_gap(local_fields),
        }
    }

    /// When the run after one that started at `last` (milliseconds) is due. `None` for a cron line
    /// that never comes round.
    pub fn next_after(&self, last: i64) -> Option<i64> {
        match self {
            Schedule::Every(seconds) => Some(last + *seconds as i64 * 1000),
            Schedule::Cron(cron) => cron.next_after(last.div_euclid(1000), local_fields).map(|at| at * 1000),
        }
    }
}

/// `90s`, `5m`, `1h`, `2d`: a number of seconds as the shortest duration word.
pub fn format_gap(seconds: u64) -> String {
    for (unit, size) in [("d", 86_400), ("h", 3600), ("m", 60)] {
        if seconds >= size && seconds.is_multiple_of(size) {
            return format!("{}{unit}", seconds / size);
        }
    }
    format!("{seconds}s")
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Cron {
    minutes: u64,
    hours: u64,
    days: u64,
    months: u64,
    weekdays: u64,
    /// Both day fields restricted: a day matching either one runs.
    either_day: bool,
}

impl Cron {
    pub fn parse(text: &str) -> Result<Cron, String> {
        let line = match text.trim().to_ascii_lowercase().as_str() {
            "@hourly" => "0 * * * *".to_string(),
            "@daily" | "@midnight" => "0 0 * * *".to_string(),
            "@weekly" => "0 0 * * 0".to_string(),
            "@monthly" => "0 0 1 * *".to_string(),
            "@yearly" | "@annually" => "0 0 1 1 *".to_string(),
            word if word.starts_with('@') => {
                return Err(format!("'{word}' is not one of @hourly, @daily, @weekly, @monthly, @yearly"));
            }
            line => line.to_string(),
        };
        let parts: Vec<&str> = line.split_whitespace().collect();
        let [minute, hour, day, month, weekday] = parts[..] else {
            return Err(format!("'{text}' needs five fields: minute, hour, day, month, weekday"));
        };
        const MONTHS: &[&str] = &["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
        const DAYS: &[&str] = &["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
        let mut weekdays = field(weekday, "weekday", 0, 7, DAYS, 0)?;
        if weekdays & (1 << 7) != 0 {
            weekdays = (weekdays | 1) & !(1 << 7);
        }
        Ok(Cron {
            minutes: field(minute, "minute", 0, 59, &[], 0)?,
            hours: field(hour, "hour", 0, 23, &[], 0)?,
            days: field(day, "day", 1, 31, &[], 0)?,
            months: field(month, "month", 1, 12, MONTHS, 1)?,
            weekdays,
            either_day: !day.starts_with('*') && !weekday.starts_with('*'),
        })
    }

    fn day_matches(&self, at: &Fields) -> bool {
        let day = self.days & (1 << at.day) != 0;
        let weekday = self.weekdays & (1 << at.weekday) != 0;
        self.months & (1 << at.month) != 0 && if self.either_day { day || weekday } else { day && weekday }
    }

    /// The first whole minute after `after` (seconds) that matches. Steps an hour at a time over
    /// hours and days that don't match, in real seconds, so a clock change can't skip a run.
    pub fn next_after(&self, after: i64, local: impl Fn(i64) -> Fields) -> Option<i64> {
        let mut at = (after.div_euclid(60) + 1) * 60;
        let end = after + HORIZON_SECONDS;
        while at <= end {
            let fields = local(at);
            if !self.day_matches(&fields) || self.hours & (1 << fields.hour) == 0 {
                at += (60 - fields.minute as i64) * 60;
            } else if self.minutes & (1 << fields.minute) == 0 {
                at += 60;
            } else {
                return Some(at);
            }
        }
        None
    }

    /// The shortest wait between two runs over the coming year (or its first 2,000 runs).
    fn shortest_gap(&self, local: impl Fn(i64) -> Fields + Copy) -> u64 {
        let start = now_seconds();
        let mut shortest = u64::MAX;
        let Some(mut previous) = self.next_after(start, local) else { return shortest };
        for _ in 0..2000 {
            let Some(next) = self.next_after(previous, local) else { break };
            shortest = shortest.min((next - previous) as u64);
            if next - start > 366 * 86_400 || shortest == 60 {
                break;
            }
            previous = next;
        }
        shortest
    }
}

/// One cron field as a bit per allowed value.
fn field(text: &str, name: &str, low: u32, high: u32, names: &[&str], first_name: u32) -> Result<u64, String> {
    let bad = || format!("'{text}' is not a valid {name} ({low}-{high})");
    let value = |word: &str| -> Result<u32, String> {
        if let Some(index) = names.iter().position(|known| *known == word) {
            return Ok(index as u32 + first_name);
        }
        word.parse::<u32>().ok().filter(|number| (low..=high).contains(number)).ok_or_else(bad)
    };
    let mut bits = 0u64;
    for part in text.split(',') {
        let (range, step) = match part.split_once('/') {
            Some((range, step)) => (range, step.parse::<u32>().ok().filter(|step| *step > 0).ok_or_else(bad)?),
            None => (part, 1),
        };
        let (from, to) = match range {
            "*" => (low, high),
            _ => match range.split_once('-') {
                Some((from, to)) => (value(from)?, value(to)?),
                None if part.contains('/') => (value(range)?, high),
                None => {
                    let single = value(range)?;
                    (single, single)
                }
            },
        };
        if from > to {
            return Err(bad());
        }
        for number in (from..=to).step_by(step as usize) {
            bits |= 1 << number;
        }
    }
    Ok(bits)
}

fn now_seconds() -> i64 {
    crate::db::now_millis().div_euclid(1000)
}

/// The clock fields of `seconds` in UTC.
pub fn utc_fields(seconds: i64) -> Fields {
    let days = seconds.div_euclid(86_400);
    let of_day = seconds.rem_euclid(86_400);
    let (_, month, day) = civil_from_days(days);
    Fields {
        minute: (of_day / 60 % 60) as u32,
        hour: (of_day / 3600) as u32,
        day,
        month,
        weekday: (days + 4).rem_euclid(7) as u32,
    }
}

/// Howard Hinnant's days-to-date: (year, month 1-12, day 1-31) of days since 1970-01-01.
pub(crate) fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = (doy - (153 * mp + 2) / 5 + 1) as u32;
    let month = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    (yoe + era * 400 + i64::from(month <= 2), month, day)
}

/// The clock fields of `seconds` in this computer's time zone.
pub fn local_fields(seconds: i64) -> Fields {
    // `struct tm` begins with these nine ints everywhere; the rest (offset and zone name on Unix)
    // goes in the padding.
    #[repr(C)]
    struct Tm {
        sec: i32,
        min: i32,
        hour: i32,
        mday: i32,
        mon: i32,
        year: i32,
        wday: i32,
        yday: i32,
        isdst: i32,
        rest: [u64; 8],
    }
    let mut tm = Tm { sec: 0, min: 0, hour: 0, mday: 0, mon: 0, year: 0, wday: 0, yday: 0, isdst: 0, rest: [0; 8] };
    #[cfg(unix)]
    let ok = {
        unsafe extern "C" {
            fn localtime_r(time: *const i64, result: *mut Tm) -> *mut Tm;
        }
        // SAFETY: both pointers are to live values of the right size; `Tm` is larger than `struct tm`.
        !unsafe { localtime_r(&seconds, &mut tm) }.is_null()
    };
    #[cfg(windows)]
    let ok = {
        unsafe extern "C" {
            fn _localtime64_s(result: *mut Tm, time: *const i64) -> i32;
        }
        // SAFETY: as above.
        unsafe { _localtime64_s(&mut tm, &seconds) == 0 }
    };
    #[cfg(not(any(unix, windows)))]
    let ok = false;
    if !ok {
        return utc_fields(seconds);
    }
    Fields {
        minute: tm.min as u32,
        hour: tm.hour as u32,
        day: tm.mday as u32,
        month: tm.mon as u32 + 1,
        weekday: tm.wday as u32,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 2026-12-14 00:00 UTC, a Monday.
    const MONDAY: i64 = 1_797_206_400;

    fn next(line: &str, after: i64) -> Option<i64> {
        Cron::parse(line).unwrap().next_after(after, utc_fields)
    }

    #[test]
    fn utc_fields_know_the_calendar() {
        assert_eq!(utc_fields(MONDAY), Fields { minute: 0, hour: 0, day: 14, month: 12, weekday: 1 });
        assert_eq!(utc_fields(951_782_400), Fields { minute: 0, hour: 0, day: 29, month: 2, weekday: 2 });
        assert_eq!(utc_fields(0).weekday, 4);
    }

    #[test]
    fn cron_lines_find_their_next_minute() {
        // Weekdays at 9: from Monday midnight, Monday 9:00; from Friday 9:00, the next Monday.
        assert_eq!(next("0 9 * * 1-5", MONDAY), Some(MONDAY + 9 * 3600));
        assert_eq!(next("0 9 * * mon-fri", MONDAY + 4 * 86_400 + 9 * 3600), Some(MONDAY + 7 * 86_400 + 9 * 3600));
        // Strictly after: a run at 9:00 isn't due again at 9:00.
        assert_eq!(next("*/15 * * * *", MONDAY), Some(MONDAY + 15 * 60));
        assert_eq!(next("*/15 * * * *", MONDAY + 1), Some(MONDAY + 15 * 60));
        assert_eq!(next("@hourly", MONDAY + 30 * 60), Some(MONDAY + 3600));
        assert_eq!(next("@weekly", MONDAY), Some(MONDAY + 6 * 86_400));
        assert_eq!(next("0 0 * * 7", MONDAY), Some(MONDAY + 6 * 86_400));
        assert_eq!(next("@monthly", MONDAY), Some(MONDAY + 18 * 86_400));
        assert_eq!(next("@yearly", MONDAY), Some(MONDAY + 18 * 86_400));
        assert_eq!(next("30 8-18/5 * dec *", MONDAY), Some(MONDAY + 8 * 3600 + 30 * 60));
        assert_eq!(next("0 12 1,15 * *", MONDAY), Some(MONDAY + 86_400 + 12 * 3600));
        // Both day fields restricted: either one runs (the 1st, or any Friday).
        assert_eq!(next("0 0 1 * fri", MONDAY), Some(MONDAY + 4 * 86_400));
        assert_eq!(next("0 0 30 2 *", MONDAY), None);
    }

    #[test]
    fn schedules_parse_durations_and_cron_and_say_what_is_wrong() {
        assert_eq!(Schedule::parse("5m"), Ok(Schedule::Every(300)));
        assert!(Schedule::parse(" 0 9 * * 1-5 ").unwrap().is_cron());
        assert!(Schedule::parse("@daily").unwrap().is_cron());
        for (line, says) in [
            ("0 9 * *", "neither a duration"),
            ("61 * * * *", "not a valid minute"),
            ("0 24 * * *", "not a valid hour"),
            ("0 0 0 * *", "not a valid day"),
            ("0 0 * 13 *", "not a valid month"),
            ("0 0 * * 8", "not a valid weekday"),
            ("*/0 * * * *", "not a valid minute"),
            ("5-1 * * * *", "not a valid minute"),
            ("@often", "not one of"),
            ("0 0 30 2 *", "never comes round"),
            ("soon", "neither a duration"),
        ] {
            let error = Schedule::parse(line).unwrap_err();
            assert!(error.contains(says), "{line}: {error}");
        }
    }

    #[test]
    fn the_shortest_gap_is_how_often_it_can_run() {
        assert_eq!(Cron::parse("*/5 * * * *").unwrap().shortest_gap(utc_fields), 300);
        assert_eq!(Cron::parse("0 9,17 * * *").unwrap().shortest_gap(utc_fields), 8 * 3600);
        assert_eq!(Cron::parse("@daily").unwrap().shortest_gap(utc_fields), 86_400);
        assert_eq!(Schedule::Every(600).shortest_gap(), 600);
        assert_eq!([90, 300, 3600, 86_400, 7200].map(format_gap), ["90s", "5m", "1h", "1d", "2h"]);
    }

    #[test]
    fn local_time_matches_the_zone() {
        // Whatever the zone, the local minute is the UTC minute for whole- and half-hour zones.
        let now = now_seconds();
        let local = local_fields(now);
        assert!(local.month >= 1 && local.month <= 12 && local.weekday <= 6 && local.hour <= 23);
        assert!(
            local.minute == utc_fields(now).minute
                || (local.minute + 30) % 60 == utc_fields(now).minute
                || (local.minute + 15) % 60 == utc_fields(now).minute
                || (local.minute + 45) % 60 == utc_fields(now).minute
        );
    }
}
