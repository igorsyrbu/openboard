//! Work items that repeat: the rule on an item, the date after this one, and what the next item
//! takes over from the finished one. `store::start_next` puts them together when one is finished.
//!
//! A rule is stored as the words people type: `daily`, `weekdays`, `weekly`, `2 weeks`, `monthly`.
//! Monthly from the 29th, 30th, or 31st remembers that day (`monthly 31`) once a short month has
//! cut it: January 31, February 28, March 31.

use std::fmt;

use crate::connector::schedule::civil_from_days;
use crate::error::CoreError;
use crate::model::{days_in_month, validate_date};

const MAX_WEEKS: u32 = 52;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Rule {
    Daily,
    Weekdays,
    Weeks(u32),
    /// With the day of the month it aims for when that's past the 28th.
    Monthly(Option<u32>),
}

impl Rule {
    pub fn parse(text: &str) -> Result<Self, CoreError> {
        let words = text.trim().to_lowercase();
        let words = words.strip_prefix("every ").unwrap_or(&words).trim();
        let number = |text: &str| text.trim().parse::<u32>().ok();
        match words {
            "daily" | "day" => Some(Self::Daily),
            "weekdays" | "weekday" => Some(Self::Weekdays),
            "weekly" | "week" => Some(Self::Weeks(1)),
            "monthly" | "month" => Some(Self::Monthly(None)),
            _ => {
                if let Some(day) = words.strip_prefix("monthly ") {
                    number(day).filter(|day| (29..=31).contains(day)).map(|day| Self::Monthly(Some(day)))
                } else {
                    words
                        .strip_suffix(" weeks")
                        .or_else(|| words.strip_suffix(" week"))
                        .and_then(number)
                        .filter(|weeks| (1..=MAX_WEEKS).contains(weeks))
                        .map(Self::Weeks)
                }
            }
        }
        .ok_or_else(|| {
            CoreError::invalid(format!(
                "'{text}' is not a way to repeat. Use daily, weekdays, weekly, 2 weeks (up to {MAX_WEEKS}), or monthly."
            ))
        })
    }

    /// The first date on the rule after both `due` and `today`, so finishing late skips the dates
    /// that went by, and the rule to go on with. Without a due date it counts from today. `None`
    /// past the year 9999, where dates end.
    pub fn next(self, due: Option<&str>, today: &str) -> Result<Option<(String, Self)>, CoreError> {
        let today = days(today)?;
        let due = due.map(days).transpose()?.unwrap_or(today);
        let after = due.max(today);
        let (next, rule) = match self {
            Self::Daily => (after + 1, self),
            Self::Weekdays => {
                // Day 0, January 1, 1970, was a Thursday; 2 and 3 are the weekend.
                let weekend = |day: i64| matches!(day.rem_euclid(7), 2 | 3);
                ((after + 1..).find(|day| !weekend(*day)).unwrap_or(after + 1), self)
            }
            Self::Weeks(weeks) => {
                let step = i64::from(weeks) * 7;
                (due + ((after - due) / step + 1) * step, self)
            }
            Self::Monthly(aim) => {
                let (year, month, day) = civil_from_days(due);
                // The remembered day counts only while the due date is where a short month cut it:
                // once someone moves the date, the new day is the one to keep.
                let cut = day == days_in(year, month);
                let aim = aim.filter(|aim| cut && *aim > day).unwrap_or(day);
                let next = (1..)
                    .map(|months| {
                        let month0 = i64::from(month) - 1 + months;
                        let (year, month) = (year + month0 / 12, (month0 % 12) as u32 + 1);
                        days_from_civil(year, month, aim.min(days_in(year, month)))
                    })
                    .find(|next| *next > after)
                    .unwrap_or(after + 1);
                (next, Self::Monthly(Some(aim).filter(|aim| *aim > 28)))
            }
        };
        let (year, month, day) = civil_from_days(next);
        Ok((year <= 9999).then(|| (format!("{year:04}-{month:02}-{day:02}"), rule)))
    }
}

impl fmt::Display for Rule {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Daily => formatter.write_str("daily"),
            Self::Weekdays => formatter.write_str("weekdays"),
            Self::Weeks(1) => formatter.write_str("weekly"),
            Self::Weeks(weeks) => write!(formatter, "{weeks} weeks"),
            Self::Monthly(None) => formatter.write_str("monthly"),
            Self::Monthly(Some(day)) => write!(formatter, "monthly {day}"),
        }
    }
}

/// A rule as typed, in the form the store keeps. Empty is none.
pub(crate) fn normalized(text: &str) -> Result<String, CoreError> {
    if text.trim().is_empty() { Ok(String::new()) } else { Ok(Rule::parse(text)?.to_string()) }
}

/// A stored rule as people see it: without the day a monthly one remembers.
pub(crate) fn words(stored: &str) -> &str {
    if stored.starts_with("monthly ") { "monthly" } else { stored }
}

/// The id of the item that follows `id`. It's always the same one, so two devices that finish an
/// item apart, or finishing it again after moving it back, make one next item and not two.
pub(crate) fn next_id(id: &str) -> String {
    const SERIES: uuid::Uuid = uuid::Uuid::from_u128(0x6f1d_0c52_7a3e_4b8e_9d57_21c4_8e90_b3fa);
    uuid::Uuid::new_v5(&SERIES, id.as_bytes()).to_string()
}

/// `notes` with every checklist box empty again. Code blocks stay as they are.
pub(crate) fn unticked(notes: &str) -> String {
    // The mark that opened the code block we're in, and how many of it.
    let mut fence: Option<(char, usize)> = None;
    let lines: Vec<String> = notes
        .split('\n')
        .map(|line| {
            let text = line.trim_start();
            if let Some(mark) = text.chars().next().filter(|mark| matches!(mark, '`' | '~')) {
                let rest = text.trim_start_matches(mark);
                let length = text.len() - rest.len();
                match fence {
                    Some((open, least)) if mark == open && length >= least && rest.trim().is_empty() => fence = None,
                    // "```code```" on one line is no block.
                    None if length >= 3 && !(mark == '`' && rest.contains('`')) => fence = Some((mark, length)),
                    _ => {}
                }
            }
            let item = text.strip_prefix(['-', '*', '+']).or_else(|| {
                let rest = text.trim_start_matches(|c: char| c.is_ascii_digit());
                if rest.len() < text.len() { rest.strip_prefix(['.', ')']) } else { None }
            });
            match item.map(str::trim_start) {
                Some(rest)
                    if fence.is_none()
                        && item != Some(rest)
                        && (rest.starts_with("[x] ") || rest.starts_with("[X] ") || rest == "[x]" || rest == "[X]") =>
                {
                    let mark = line.len() - rest.len();
                    format!("{}[ ]{}", &line[..mark], &rest[3..])
                }
                _ => line.to_string(),
            }
        })
        .collect();
    lines.join("\n")
}

/// Days since January 1, 1970 of a `YYYY-MM-DD` date.
fn days(date: &str) -> Result<i64, CoreError> {
    validate_date(date)?;
    let part = |range: std::ops::Range<usize>| date[range].parse::<u32>().unwrap_or_default();
    Ok(days_from_civil(i64::from(part(0..4)), part(5..7), part(8..10)))
}

fn days_in(year: i64, month: u32) -> u32 {
    days_in_month(year as u32, month)
}

/// The inverse of `civil_from_days`, also Howard Hinnant's.
fn days_from_civil(year: i64, month: u32, day: u32) -> i64 {
    let year = if month <= 2 { year - 1 } else { year };
    let era = year.div_euclid(400);
    let of_era = year.rem_euclid(400);
    let shifted = i64::from(if month > 2 { month - 3 } else { month + 9 });
    let of_year = (153 * shifted + 2) / 5 + i64::from(day) - 1;
    era * 146_097 + of_era * 365 + of_era / 4 - of_era / 100 + of_year - 719_468
}

#[cfg(test)]
mod tests {
    use super::*;

    fn next(rule: &str, due: &str, today: &str) -> String {
        Rule::parse(rule).unwrap().next(Some(due), today).unwrap().unwrap().0
    }

    #[test]
    fn rules_read_the_words_people_type_and_nothing_else() {
        for (typed, stored) in [
            ("daily", "daily"),
            (" Weekdays ", "weekdays"),
            ("weekly", "weekly"),
            ("1 week", "weekly"),
            ("every 2 weeks", "2 weeks"),
            ("every day", "daily"),
            ("every weekday", "weekdays"),
            ("every week", "weekly"),
            ("every month", "monthly"),
            ("52 weeks", "52 weeks"),
            ("monthly", "monthly"),
            ("monthly 31", "monthly 31"),
            ("", ""),
        ] {
            assert_eq!(normalized(typed).unwrap(), stored, "{typed}");
        }
        for bad in ["yearly", "0 weeks", "53 weeks", "-1 weeks", "weeks", "monthly 28", "monthly 32", "every"] {
            assert!(normalized(bad).is_err(), "{bad}");
        }
        assert_eq!(words("monthly 31"), "monthly");
    }

    #[test]
    fn the_next_date_keeps_to_the_schedule_and_skips_what_went_by() {
        // 2026-01-05 is a Monday.
        assert_eq!(next("weekly", "2026-01-05", "2026-01-05"), "2026-01-12");
        assert_eq!(next("weekly", "2026-01-05", "2026-01-07"), "2026-01-12");
        assert_eq!(next("weekly", "2026-01-05", "2026-01-14"), "2026-01-19");
        assert_eq!(next("weekly", "2026-01-05", "2026-01-02"), "2026-01-12", "finished early");
        assert_eq!(next("weekly", "2026-01-05", "2026-01-12"), "2026-01-19", "never due the day it's made");
        assert_eq!(next("2 weeks", "2026-01-05", "2026-01-07"), "2026-01-19");
        assert_eq!(next("2 weeks", "2026-01-05", "2026-01-20"), "2026-02-02");
        assert_eq!(next("daily", "2026-01-05", "2026-01-09"), "2026-01-10");
        assert_eq!(next("weekdays", "2026-01-09", "2026-01-09"), "2026-01-12", "Friday to Monday");
        assert_eq!(next("weekdays", "2026-01-06", "2026-01-10"), "2026-01-12", "finished on a Saturday");
        assert_eq!(next("weekdays", "2026-01-05", "2026-01-05"), "2026-01-06");
        assert_eq!(next("daily", "2027-12-31", "2027-12-31"), "2028-01-01");
        assert_eq!(next("daily", "2028-02-28", "2028-02-28"), "2028-02-29");
    }

    #[test]
    fn without_a_due_date_it_counts_from_today() {
        let next = |rule: &str| Rule::parse(rule).unwrap().next(None, "2026-01-09").unwrap().unwrap().0;
        assert_eq!(next("daily"), "2026-01-10");
        assert_eq!(next("weekdays"), "2026-01-12");
        assert_eq!(next("weekly"), "2026-01-16");
        assert_eq!(next("monthly"), "2026-02-09");
    }

    #[test]
    fn monthly_comes_back_to_the_day_a_short_month_cut() {
        let mut due = "2026-01-31".to_string();
        let mut rule = Rule::parse("monthly").unwrap();
        let mut dates = Vec::new();
        for _ in 0..4 {
            (due, rule) = rule.next(Some(&due), &due).unwrap().unwrap();
            dates.push(due.clone());
        }
        assert_eq!(dates, ["2026-02-28", "2026-03-31", "2026-04-30", "2026-05-31"]);
        assert_eq!(rule.to_string(), "monthly 31");

        // Moved to another day since: that day is the one to keep.
        assert_eq!(next("monthly 31", "2026-02-15", "2026-02-15"), "2026-03-15");
        assert_eq!(next("monthly 30", "2026-03-31", "2026-03-31"), "2026-04-30");
        // The 28th by choice stays the 28th.
        assert_eq!(next("monthly", "2026-02-28", "2026-02-28"), "2026-03-28");
        assert_eq!(next("monthly", "2026-01-30", "2028-02-10"), "2028-02-29");
        assert_eq!(next("monthly", "2026-01-31", "2026-03-05"), "2026-03-31", "late by a month");
        assert_eq!(next("monthly", "2026-12-15", "2026-12-15"), "2027-01-15");
    }

    #[test]
    fn dates_end_with_the_year_9999() {
        assert_eq!(Rule::Daily.next(Some("9999-12-31"), "2026-01-01").unwrap(), None);
        assert_eq!(next("monthly", "0001-01-31", "2026-01-31"), "2026-02-28");
    }

    #[test]
    fn ticked_boxes_are_empty_again_outside_code() {
        let notes = "Intro [x] not a box\n- [x] One\n  * [X] Nested\n1. [x] Numbered\n- [ ] Open\n-[x] no\n```\n- [x] code\n```\n- [x]";
        assert_eq!(
            unticked(notes),
            "Intro [x] not a box\n- [ ] One\n  * [ ] Nested\n1. [ ] Numbered\n- [ ] Open\n-[x] no\n```\n- [x] code\n```\n- [ ]"
        );
        // A fence closes with its own mark, and code within one line opens nothing.
        assert_eq!(unticked("```make test```\n- [x] a"), "```make test```\n- [ ] a");
        assert_eq!(unticked("````\n```\n~~~\n- [x] code\n````\n- [x] a"), "````\n```\n~~~\n- [x] code\n````\n- [ ] a");
        assert_eq!(unticked("```sh\n- [x] code\n```sh\n- [x] code"), "```sh\n- [x] code\n```sh\n- [x] code");
        assert_eq!(unticked("- [x] été\r\n"), "- [ ] été\r\n");
    }
}
