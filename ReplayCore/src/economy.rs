//! The recorder's net income, using the existing managed ledger as the fallback.
use serde::Deserialize;
use serde_json::{from_str, value::RawValue as Raw};

#[derive(Deserialize)]
struct Bonuses<'a> {
    #[serde(borrow)]
    base: Vec<[&'a Raw; 4]>,
    #[serde(borrow)]
    r#mod: Vec<[&'a Raw; 4]>,
    #[serde(borrow)]
    sse: Vec<[&'a Raw; 4]>,
}

fn integer(value: &Raw) -> Option<i64> {
    value.get().parse().ok()
}

fn multiplier(value: &Raw) -> Option<(i128, i128)> {
    let text = value.get();
    let (whole, fraction) = text.split_once('.').unwrap_or((text, ""));
    let unsigned = whole.strip_prefix('-').unwrap_or(whole);
    if unsigned.is_empty()
        || unsigned.len() + fraction.len() > 15
        || fraction.len() > 9
        || !unsigned
            .bytes()
            .chain(fraction.bytes())
            .all(|b| b.is_ascii_digit())
    {
        return None;
    }
    let denominator = 10_i128.pow(fraction.len() as u32);
    let whole = unsigned.parse::<i128>().ok()?;
    let fraction = if fraction.is_empty() {
        0
    } else {
        fraction.parse::<i128>().ok()?
    };
    let magnitude = whole * denominator + fraction;
    Some((
        if text.starts_with('-') {
            -magnitude
        } else {
            magnitude
        },
        denominator,
    ))
}

fn scaled(amount: i64, (numerator, denominator): (i128, i128)) -> Option<i64> {
    let product = i128::from(amount).checked_mul(numerator)?;
    // decimal's maximum 96-bit coefficient. Let C# handle decimal rounding outside this bound.
    if product.unsigned_abs() > (1_u128 << 96) - 1 {
        return None;
    }
    (product / denominator + i128::from(product % denominator > 0))
        .try_into()
        .ok()
}

pub(super) fn net_credits(fields: &[&Raw]) -> Option<i64> {
    for i in [4, 7, 8, 9] {
        fields.get(i)?;
    }
    if [4, 7, 8, 9]
        .iter()
        .map(|&i| fields[i].get().len())
        .sum::<usize>()
        > 65536
    {
        return None;
    }
    let initial: [&Raw; 5] = from_str(fields[7].get()).ok()?;
    // serde's fixed-array Deserialize covers arrays up to 32 fields.
    let common: [&Raw; 32] = from_str(fields[8].get()).ok()?;
    let totals: [&Raw; 6] = from_str(fields[9].get()).ok()?;
    if common[15].get() != "true" {
        return None;
    }
    let premium = match integer(fields[4])? {
        0 => (1, 1),
        1 => multiplier(common[22])?,
        2 => multiplier(common[24])?,
        _ => return None,
    };
    let battle = scaled(integer(initial[0])?, premium)?;
    let mut gross = battle.checked_add(integer(initial[4])?)?;
    let bonuses: Bonuses<'_> = from_str(totals[3].get()).ok()?;
    for bonus in bonuses
        .base
        .iter()
        .chain(&bonuses.r#mod)
        .chain(&bonuses.sse)
    {
        let rate = multiplier(bonus[1])?;
        let extra = if rate.0 == 0 {
            integer(bonus[3])?
        } else {
            scaled(battle, rate)?
        };
        gross = gross.checked_add(extra)?;
    }
    // ceil(x - n) = ceil(x) - n for an integer n.
    let mut available = scaled(gross, multiplier(common[30])?)?
        .checked_sub(integer(initial[1])?)?
        .max(0);
    for (cost, flag) in [(1, 29), (4, 29), (5, 26), (9, 27), (11, 28)] {
        match common[flag].get() {
            "true" => available = available.checked_sub(integer(common[cost])?)?,
            "false" => (),
            _ => return None,
        }
    }
    Some(available)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{json, Value};

    fn read(data: &Value) -> Option<i64> {
        let text = data.to_string();
        let fields: Vec<&Raw> = from_str(&text).ok()?;
        net_credits(&fields)
    }

    #[test]
    fn original_ledger_and_unused_fields() {
        let mut common = json!(vec![0; 32]);
        common[1] = json!(127500);
        common[4] = json!(32520);
        common[9] = json!(336000);
        common[15] = json!(true);
        common[24] = json!(1.5);
        common[30] = json!(1);
        for (index, flag) in [false, true, false, true].into_iter().enumerate() {
            common[26 + index] = json!(flag);
        }
        let mut data = json!([0,0,0,0,2,0,0,[366311,0,0,2103,0],common,
            [0,0,0,{"sse":[],"base":[],"mod":[[1,1.6,true,null]]},0,0]]);
        assert_eq!(read(&data), Some(932595));
        data[8][27] = json!(false);
        assert_eq!(read(&data), Some(1268595));
        data[7][0] = json!(0);
        assert_eq!(read(&data), Some(-160020));
        data[8][29] = json!(0);
        assert_eq!(read(&data), None);
    }

    #[test]
    fn ceil_and_unsupported_decimal() {
        assert_eq!(scaled(100, (11, 10)), Some(110));
        assert_eq!(scaled(101, (-15, 100)), Some(-15));
        assert_eq!(scaled(1, (1, 10)), Some(1));
        assert_eq!(scaled(i64::MAX, (2, 1)), None);
        assert!(multiplier(from_str("1e-1").unwrap()).is_none());
    }
}
