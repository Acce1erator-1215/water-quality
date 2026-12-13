//! Replay-only Blowfish. Independent blocks can run side by side on one CPU.
//! The running XOR belongs to the replay format and must stay in file order.
use crate::schedule::{P, S};

#[inline(always)]
fn f(x: u32) -> u32 {
    let [a, b, c, d] = x.to_be_bytes();
    (S[a as usize].wrapping_add(S[256 + b as usize]) ^ S[512 + c as usize])
        .wrapping_add(S[768 + d as usize])
}

#[inline(always)]
fn group<const N: usize>(buf: &mut [u8], previous: &mut u64) {
    let mut l = [0u32; N];
    let mut r = [0u32; N];
    for i in 0..N {
        let block = &buf[i * 8..i * 8 + 8];
        l[i] = u32::from_be_bytes(block[..4].try_into().unwrap());
        r[i] = u32::from_be_bytes(block[4..].try_into().unwrap());
    }
    for j in (1..=8).rev() {
        for i in 0..N {
            l[i] ^= P[2 * j + 1];
            r[i] ^= f(l[i]);
        }
        for i in 0..N {
            r[i] ^= P[2 * j];
            l[i] ^= f(r[i]);
        }
    }
    for i in 0..N {
        *previous ^= ((r[i] ^ P[0]) as u64) << 32 | (l[i] ^ P[1]) as u64;
        buf[i * 8..i * 8 + 8].copy_from_slice(&previous.to_be_bytes());
    }
}

pub fn decode(buf: &mut [u8], previous: &mut u64) {
    let mut groups = buf.chunks_exact_mut(32);
    for g in &mut groups {
        group::<4>(g, previous);
    }
    for g in groups.into_remainder().chunks_exact_mut(8) {
        group::<1>(g, previous);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use blowfish::{
        cipher::{BlockDecrypt, KeyInit},
        Blowfish,
    };

    #[test]
    fn matches_reference_including_tails_and_split_reads() {
        let cipher: Blowfish = Blowfish::new_from_slice(&[
            0x29, 0xb7, 0xc9, 0x09, 0x38, 0x3f, 0x84, 0x88, 0xfa, 0x98, 0xec, 0x4e, 0x13, 0x19,
            0x79, 0xfb,
        ])
        .unwrap();
        let mut seed = 71u64;
        let mut reference = 0u64;
        let mut actual = 0u64;
        for count in [0, 1, 2, 3, 4, 5, 63, 8192, 71] {
            let mut data = vec![0; 8 * count];
            for b in &mut data {
                seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1);
                *b = (seed >> 48) as u8;
            }
            let mut expected = data.clone();
            for chunk in expected.chunks_exact_mut(8) {
                cipher.decrypt_block(chunk.into());
                reference ^= u64::from_be_bytes(chunk.try_into().unwrap());
                chunk.copy_from_slice(&reference.to_be_bytes());
            }
            decode(&mut data, &mut actual);
            assert_eq!(data, expected);
            assert_eq!(actual, reference);
        }
    }
}
