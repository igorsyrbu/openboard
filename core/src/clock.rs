//! The edit clock: a hybrid logical clock that orders edits across devices.
//!
//! A clock reads `<wall ms, 13 digits>-<counter, 4 hex>-<device id>`, for example
//! `1765551234567-0003-d8f2a1c45e9b0377`, so comparing two clocks as strings orders them the same
//! way as the edits they stand for. Wall time alone can't do that: a Mac whose clock runs ahead
//! would win every clash. The clock never goes back, even when the system clock does, and moves
//! past every clock it has seen from another device, so a later edit always gets a larger clock.
//! Equal walls and counters fall back to the device id, so every device picks the same winner.

use std::fmt;

use crate::error::CoreError;

/// How far ahead of this device's time an incoming clock may be. Further than that, the other
/// device's clock is broken, and taking it would put every later edit here in its future.
pub(crate) const MAX_AHEAD_MS: i64 = 24 * 60 * 60 * 1000;

const MAX_COUNTER: u32 = 0xffff;

#[derive(Debug, Clone, PartialEq, Eq, PartialOrd, Ord)]
pub(crate) struct Clock {
    pub wall: i64,
    pub counter: u32,
    pub device: String,
}

impl Clock {
    /// Reads a clock written by [`Clock::to_string`]; anything else is `None`.
    pub fn parse(text: &str) -> Option<Self> {
        let mut parts = text.splitn(3, '-');
        let (wall, counter, device) = (parts.next()?, parts.next()?, parts.next()?);
        if wall.len() != 13 || counter.len() != 4 || !is_device_id(device) {
            return None;
        }
        Some(Self {
            wall: wall.parse().ok().filter(|wall: &i64| *wall >= 0)?,
            counter: u32::from_str_radix(counter, 16).ok()?,
            device: device.into(),
        })
    }

    /// The clock for a local edit made at `now`, after `last`, the latest clock this device gave or saw.
    pub fn tick(last: Option<&Clock>, now: i64, device: &str) -> Self {
        let now = now.max(0);
        match last {
            Some(last) if last.wall >= now => Self::after(last.wall, last.counter, device),
            _ => Self { wall: now, counter: 0, device: device.into() },
        }
    }

    /// The clock this device moves to on taking `incoming` from another device at `now`: past both
    /// `last` and `incoming`. An incoming clock more than [`MAX_AHEAD_MS`] ahead of `now` is refused.
    pub fn receive(last: Option<&Clock>, incoming: &Clock, now: i64, device: &str) -> Result<Self, CoreError> {
        if incoming.wall - now > MAX_AHEAD_MS {
            return Err(CoreError::invalid(format!(
                "A change from device {} is dated more than a day ahead of this device's clock.",
                incoming.device
            )));
        }
        let now = now.max(0);
        let latest = match last {
            Some(last) if (last.wall, last.counter) > (incoming.wall, incoming.counter) => last,
            _ => incoming,
        };
        Ok(if latest.wall >= now {
            Self::after(latest.wall, latest.counter, device)
        } else {
            Self { wall: now, counter: 0, device: device.into() }
        })
    }

    /// The next clock after `wall` and `counter`. A full counter moves on to the next millisecond.
    fn after(wall: i64, counter: u32, device: &str) -> Self {
        if counter >= MAX_COUNTER {
            Self { wall: wall + 1, counter: 0, device: device.into() }
        } else {
            Self { wall, counter: counter + 1, device: device.into() }
        }
    }
}

impl fmt::Display for Clock {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "{:013}-{:04x}-{}", self.wall, self.counter, self.device)
    }
}

/// A device id: 16 lowercase hex characters.
pub(crate) fn is_device_id(text: &str) -> bool {
    text.len() == 16 && text.bytes().all(|byte| matches!(byte, b'0'..=b'9' | b'a'..=b'f'))
}

#[cfg(test)]
mod tests {
    use super::*;

    const HERE: &str = "aaaaaaaaaaaaaaaa";
    const THERE: &str = "bbbbbbbbbbbbbbbb";

    fn clock(wall: i64, counter: u32, device: &str) -> Clock {
        Clock { wall, counter, device: device.into() }
    }

    #[test]
    fn a_clock_reads_back_what_it_writes_and_sorts_as_text() {
        let written = clock(1_765_551_234_567, 3, HERE).to_string();
        assert_eq!(written, "1765551234567-0003-aaaaaaaaaaaaaaaa");
        assert_eq!(Clock::parse(&written), Some(clock(1_765_551_234_567, 3, HERE)));

        let ordered = [clock(999, 0xffff, THERE), clock(1000, 0, HERE), clock(1000, 1, HERE), clock(1000, 1, THERE)];
        for pair in ordered.windows(2) {
            assert!(pair[0] < pair[1]);
            assert!(pair[0].to_string() < pair[1].to_string(), "{} sorts before {}", pair[0], pair[1]);
        }

        for bad in ["", "1765551234567-0003", "176555123456-0003-aaaaaaaaaaaaaaaa", "1765551234567-3-aaaaaaaaaaaaaaaa"]
        {
            assert_eq!(Clock::parse(bad), None, "{bad:?}");
        }
        assert_eq!(Clock::parse("1765551234567-0003-AAAAAAAAAAAAAAAA"), None);
    }

    #[test]
    fn the_clock_never_goes_back() {
        let first = Clock::tick(None, 5_000, HERE);
        assert_eq!(first, clock(5_000, 0, HERE));
        // The system clock jumps back an hour: the next edit still comes after.
        let second = Clock::tick(Some(&first), 5_000 - 3_600_000, HERE);
        assert_eq!(second, clock(5_000, 1, HERE));
        let third = Clock::tick(Some(&second), 5_000, HERE);
        assert_eq!(third, clock(5_000, 2, HERE));
        // Time moves on: the counter starts again.
        assert_eq!(Clock::tick(Some(&third), 6_000, HERE), clock(6_000, 0, HERE));
        // A full counter takes the next millisecond instead of wrapping around.
        assert_eq!(Clock::tick(Some(&clock(7_000, 0xffff, HERE)), 7_000, HERE), clock(7_001, 0, HERE));
    }

    #[test]
    fn a_peer_ahead_doesnt_win_every_clash() {
        // The other Mac runs 10 minutes fast and edits first.
        let now = 1_000_000;
        let theirs = clock(now + 600_000, 0, THERE);
        let seen = Clock::receive(None, &theirs, now, HERE).unwrap();
        // An edit here after seeing theirs is newer than theirs, though the wall clock here is behind.
        let mine = Clock::tick(Some(&seen), now + 1, HERE);
        assert!(mine > theirs);
        assert!(mine.to_string() > theirs.to_string());

        // A clock far in the future is refused rather than followed.
        let broken = clock(now + MAX_AHEAD_MS + 1, 0, THERE);
        assert!(Clock::receive(None, &broken, now, HERE).is_err());
        // A peer behind doesn't pull this device back.
        let last = clock(now, 5, HERE);
        assert_eq!(Clock::receive(Some(&last), &clock(10, 0, THERE), now, HERE).unwrap(), clock(now, 6, HERE));
    }
}
