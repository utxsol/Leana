//! Loads one sBPF program into LiteSVM and runs it once per stdin line.
//!
//! Usage: `leana-litesvm-runner <program.so>`
//!
//! Each input line is the hex content of the program's single writable account.
//! The replies on stdout, one line each:
//!   `loaded` or `rejected <loader error>`   once, for the program itself
//!   `ok <cu> <account hex>`                 the program returned 0
//!   `failed <cu> <transaction error>`       the program trapped or returned non-zero
//!
//! A program that Agave refuses to load is a normal answer, so the exit code stays 0.
//! It is non-zero only when the runner itself could not do its job.

use {
    litesvm::LiteSVM,
    solana_account::Account,
    solana_address::Address,
    solana_compute_budget::compute_budget::ComputeBudget,
    solana_instruction::{AccountMeta, Instruction},
    solana_keypair::Keypair,
    solana_message::Message,
    solana_signer::Signer,
    solana_transaction::Transaction,
    std::{
        error::Error,
        io::{self, BufRead, Write},
    },
};

/// Solana's per-transaction maximum, so a long loop is judged against the real ceiling.
const MAX_COMPUTE_UNITS: u64 = 1_400_000;
/// More than any rent minimum for the small accounts used here.
const ACCOUNT_LAMPORTS: u64 = 10_000_000_000;

fn main() -> Result<(), Box<dyn Error>> {
    let path = std::env::args()
        .nth(1)
        .ok_or("usage: leana-litesvm-runner <program.so>")?;
    let program = std::fs::read(path)?;
    let mut out = io::stdout().lock();

    let mut session = Session::new()?;
    if let Err(error) = session.svm.add_program(session.program_id, &program) {
        writeln!(out, "rejected {}", one_line(&error.to_string()))?;
        return Ok(());
    }
    writeln!(out, "loaded")?;

    for line in io::stdin().lock().lines() {
        let reply = session.run(hex::decode(line?.trim())?)?;
        writeln!(out, "{reply}")?;
    }
    Ok(())
}

struct Session {
    svm: LiteSVM,
    program_id: Address,
    state: Address,
    payer: Keypair,
}

impl Session {
    fn new() -> Result<Self, Box<dyn Error>> {
        let budget = ComputeBudget {
            compute_unit_limit: MAX_COMPUTE_UNITS,
            ..ComputeBudget::new_with_defaults(false)
        };
        let mut svm = LiteSVM::default()
            .with_mainnet_features()
            .with_builtins()
            .with_lamports(u64::MAX / 2)
            .with_sysvars()
            .with_feature_accounts()
            .with_compute_budget(budget)
            .with_sigverify(false)
            .with_blockhash_check(false)
            // Identical inputs must run again, not be refused as duplicate transactions.
            .with_transaction_history(0);
        let payer = Keypair::new();
        svm.airdrop(&payer.pubkey(), ACCOUNT_LAMPORTS)
            .map_err(|failure| failure.err)?;
        Ok(Self {
            svm,
            program_id: Address::new_unique(),
            state: Address::new_unique(),
            payer,
        })
    }

    fn run(&mut self, data: Vec<u8>) -> Result<String, Box<dyn Error>> {
        let account = Account {
            lamports: ACCOUNT_LAMPORTS,
            data,
            owner: self.program_id,
            ..Account::default()
        };
        self.svm.set_account(self.state, account)?;
        let instruction = Instruction {
            program_id: self.program_id,
            accounts: vec![AccountMeta::new(self.state, false)],
            data: vec![],
        };
        let message = Message::new(&[instruction], Some(&self.payer.pubkey()));
        let transaction = Transaction::new(&[&self.payer], message, self.svm.latest_blockhash());

        match self.svm.simulate_transaction(transaction) {
            Ok(success) => {
                let after = success
                    .post_accounts
                    .iter()
                    .find(|(address, _)| *address == self.state)
                    .ok_or("the program's account is missing from the result")?;
                let cu = success.meta.compute_units_consumed;
                Ok(format!("ok {cu} {}", hex::encode(account_data(&after.1))))
            }
            Err(failure) => {
                let cu = failure.meta.compute_units_consumed;
                let detail = failure.meta.logs.join(" | ");
                let text = format!("{}: {detail}", failure.err);
                Ok(format!("failed {cu} {}", one_line(&text)))
            }
        }
    }
}

fn account_data(account: &impl solana_account::ReadableAccount) -> &[u8] {
    account.data()
}

fn one_line(text: &str) -> String {
    text.replace(['\r', '\n'], " ")
}
