//! Deploys a program through loader v3, which is where Agave applies its deploy-time ELF checks
//! (`reject_broken_elfs`). Running a program that LiteSVM added directly does not.

use {
    crate::{ACCOUNT_LAMPORTS, one_line, test_validator},
    litesvm::{LiteSVM, types::FailedTransactionMetadata},
    solana_instruction::Instruction,
    solana_instruction_error::InstructionError,
    solana_keypair::Keypair,
    solana_loader_v3_interface::{instruction as loader, state::UpgradeableLoaderState},
    solana_message::Message,
    solana_signer::Signer,
    solana_transaction::Transaction,
    solana_transaction_error::TransactionError,
    std::error::Error,
};

/// Small enough for one write transaction.
const CHUNK_BYTES: usize = 900;

/// `deployed`, or `rejected <logs>` when the loader refuses the file. Any other failure is an error.
pub fn deploy(elf: &[u8]) -> Result<String, Box<dyn Error>> {
    let mut svm = test_validator();
    let payer = Keypair::new();
    svm.airdrop(&payer.pubkey(), ACCOUNT_LAMPORTS)
        .map_err(|failure| failure.err)?;
    let buffer = fill_buffer(&mut svm, &payer, elf)?;

    let program = Keypair::new();
    let instructions = loader::deploy_with_max_program_len(
        &payer.pubkey(),
        &program.pubkey(),
        &buffer,
        &payer.pubkey(),
        svm.minimum_balance_for_rent_exemption(UpgradeableLoaderState::size_of_program()),
        elf.len(),
        true,
    )?;
    // The second instruction is the deployment; the first only creates the program account.
    match send(&mut svm, &instructions, &[&payer, &program]) {
        Ok(()) => Ok("deployed".to_owned()),
        Err(failure)
            if failure.err
                == TransactionError::InstructionError(1, InstructionError::InvalidAccountData) =>
        {
            Ok(format!(
                "rejected {}",
                one_line(&failure.meta.logs.join(" | "))
            ))
        }
        Err(failure) => Err(failure.err.into()),
    }
}

/// Writes the file into a loader buffer and returns the buffer's address.
fn fill_buffer(
    svm: &mut LiteSVM,
    payer: &Keypair,
    elf: &[u8],
) -> Result<solana_address::Address, Box<dyn Error>> {
    let buffer = Keypair::new();
    let rent =
        svm.minimum_balance_for_rent_exemption(UpgradeableLoaderState::size_of_buffer(elf.len()));
    let create = loader::create_buffer(
        &payer.pubkey(),
        &buffer.pubkey(),
        &payer.pubkey(),
        rent,
        elf.len(),
    )?;
    send(svm, &create, &[payer, &buffer]).map_err(|failure| failure.err)?;

    for (index, chunk) in elf.chunks(CHUNK_BYTES).enumerate() {
        let offset = u32::try_from(index * CHUNK_BYTES)?;
        let write = loader::write(&buffer.pubkey(), &payer.pubkey(), offset, chunk.to_vec());
        send(svm, &[write], &[payer]).map_err(|failure| failure.err)?;
    }
    Ok(buffer.pubkey())
}

fn send(
    svm: &mut LiteSVM,
    instructions: &[Instruction],
    signers: &[&Keypair],
) -> Result<(), Box<FailedTransactionMetadata>> {
    let message = Message::new(
        instructions,
        signers.first().map(|payer| payer.pubkey()).as_ref(),
    );
    let transaction = Transaction::new(signers, message, svm.latest_blockhash());
    svm.send_transaction(transaction)
        .map(|_| ())
        .map_err(Box::new)
}
