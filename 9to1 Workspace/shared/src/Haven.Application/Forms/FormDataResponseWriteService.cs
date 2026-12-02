namespace Haven.Application;

/// <summary>Persists an exact pending operation before approval and reconciles only actual committed
/// Data evidence. These methods do not issue a Home capability or execute the target mutation.</summary>
public sealed class FormDataResponseWriteService(FormDataRecordPreparationService preparation,
    FormResponseSessionService responses, IDataRecordMutationReceiptSource receipts)
{
    public async Task<FormDataWriteJournalResult> PrepareAsync(Guid formID, Guid responseID, Guid workbookID,
        Guid tableID, Guid recordID, Guid operationID, CancellationToken cancellationToken = default)
    {
        if (formID == Guid.Empty || responseID == Guid.Empty || workbookID == Guid.Empty || tableID == Guid.Empty
            || recordID == Guid.Empty || operationID == Guid.Empty) return new(false, "InvalidArgument", null);
        // A retry resumes the exact reviewed operation, even if Data has since advanced or its
        // acknowledgement was lost. Re-preparing against the latest workbook would change the
        // payload under the same idempotency key. Reading the journal rechecks the response owner;
        // returning its snapshot grants no Data mutation capability and does not execute a retry.
        var journal = await responses.ReadDataWritesAsync(formID, responseID, cancellationToken).ConfigureAwait(false);
        if (!journal.Success) return new(false, journal.Code, null);
        var previous = journal.Attempts.SingleOrDefault(item => item.Operation.OperationID == operationID);
        if (previous is not null)
            return previous.Operation.WorkbookID == workbookID && previous.Operation.TableID == tableID
                && previous.Operation.RecordID == recordID
                ? new(true, null, previous) : new(false, "DataOperationConflict", null);
        var prepared = await preparation.PrepareAsync(formID, responseID, workbookID, tableID, recordID, operationID,
            cancellationToken).ConfigureAwait(false);
        if (!prepared.Success) return new(false, prepared.Code, null);
        return await responses.QueuePreparedDataWriteAsync(prepared.Plan!, cancellationToken).ConfigureAwait(false);
    }

    public Task<FormDataWriteJournalReadResult> ReadAsync(Guid formID, Guid responseID, CancellationToken cancellationToken = default) =>
        responses.ReadDataWritesAsync(formID, responseID, cancellationToken);

    public Task<FormDataWriteJournalResult> ReconcileAsync(Guid formID, Guid responseID, Guid operationID,
        CancellationToken cancellationToken = default) =>
        responses.ReconcileDataWriteAsync(formID, responseID, operationID, receipts, cancellationToken);
}
