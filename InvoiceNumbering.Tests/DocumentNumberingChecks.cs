using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SparkFinance.Database;
using SalesInvoiceService.API.Data;
using SalesInvoiceService.API.Models;
using SalesInvoiceService.API.Repositories;
using SalesInvoiceService.API.Services;
using SalesEstimateService.API.Data;
using PurchaseOrderService.API.Data;
using BillService.API.Data;
using VendorCreditService.API.Data;
using PaymentMadeService.API.Data;
using E = SalesEstimateService.API.Models;
using P = PurchaseOrderService.API.Models;
using B = BillService.API.Models;
using V = VendorCreditService.API.Models;
using M = PaymentMadeService.API.Models;

internal static class DocumentNumberingChecks
{
    internal static async Task RunAsync(string connection, Action<bool, string> check)
    {
        await using var invoices = new SalesInvoiceDbContext(new DbContextOptionsBuilder<SalesInvoiceDbContext>().UseSqlServer(connection).Options);
        await using var estimates = new SalesEstimateDbContext(new DbContextOptionsBuilder<SalesEstimateDbContext>().UseSqlServer(connection).Options);
        await using var orders = new PurchaseOrderDbContext(new DbContextOptionsBuilder<PurchaseOrderDbContext>().UseSqlServer(connection).Options);
        await using var bills = new BillDbContext(new DbContextOptionsBuilder<BillDbContext>().UseSqlServer(connection).Options);
        await using var credits = new VendorCreditDbContext(new DbContextOptionsBuilder<VendorCreditDbContext>().UseSqlServer(connection).Options);
        await using var payments = new PaymentMadeDbContext(new DbContextOptionsBuilder<PaymentMadeDbContext>().UseSqlServer(connection).Options);
        foreach (var context in new DbContext[] { estimates, orders, bills, credits, payments })
        {
            foreach (var batch in Regex.Split(context.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await context.Database.ExecuteSqlRawAsync(batch);
                }
            }
        }
        var date = new DateOnly(2026, 12, 14);
        const string branch = "Office Beta";
        var vendorId = Guid.NewGuid();
        await invoices.Database.ExecuteSqlRawAsync("CREATE TABLE purchases.VendorMaster(Id uniqueidentifier PRIMARY KEY, IsActive bit NOT NULL)");
        await invoices.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO purchases.VendorMaster(Id,IsActive) VALUES ({vendorId},1)");
        invoices.PaymentModes.Add(new PaymentMode { Name = "Bank transfer", IsActive = true });
        invoices.CurrencyMasters.Add(new CurrencyMaster { CurrencyCode = "USD", CurrencyName = "US Dollar", DecimalPlaces = 2 });
        await invoices.SaveChangesAsync();

        var estimate = new E.SalesEstimate
        {
            ClientId = Guid.NewGuid(), ClientName = "Numbering check", Branch = branch,
            Currency = "USD", EstimateDate = date, ValidUntil = date.AddDays(7)
        };
        var estimateRepository = new SalesEstimateService.API.Repositories.SalesEstimateRepository(estimates);
        await estimateRepository.CreateAsync(estimate, default);
        check(estimate.EstimateNumber == null, "Estimate drafts have no final number.");
        var estimateVersion = estimate.RowVersion.ToArray();
        estimates.ChangeTracker.Clear();
        var sent = await estimateRepository.ChangeStatusAsync(estimate.Id, E.SalesEstimateStatus.Sent, estimateVersion, default);
        check(sent!.EstimateNumber == "QTN-02-2026-000001", "Sending an estimate saves the new format.");
        var retriedEstimate = await estimateRepository.ChangeStatusAsync(estimate.Id, E.SalesEstimateStatus.Sent, sent.RowVersion, default);
        check(retriedEstimate!.EstimateNumber == sent.EstimateNumber, "Retrying estimate send preserves its number.");

        var order = new P.PurchaseOrder
        {
            RequestId = Guid.NewGuid(), VendorId = vendorId, VendorName = "Vendor", Branch = branch,
            Currency = "USD", OrderDate = date, GrandTotal = 1000
        };
        var orderRepository = new PurchaseOrderService.API.Repositories.PurchaseOrderRepository(orders);
        await orderRepository.CreateAsync(order, default);
        var orderVersion = order.RowVersion.ToArray();
        orders.ChangeTracker.Clear();
        var issuedOrder = await orderRepository.ChangeStatusAsync(order.Id, P.PurchaseOrderStatus.Issued,
            orderVersion, (_, _) => Task.CompletedTask, default);
        check(issuedOrder!.PurchaseOrderNumber == "PUR-02-2026-000001", "Issuing a purchase order saves the new format.");

        var bill = new B.Bill
        {
            RequestId = Guid.NewGuid(), VendorId = vendorId, VendorName = "Vendor", Branch = branch,
            Currency = "USD", CurrencyDecimalPlaces = 2, BillDate = date, DueDate = date.AddDays(7), GrandTotal = 1000,
            VendorInvoiceNumber = "VENDOR-ORIGINAL-123"
        };
        var billRepository = new BillService.API.Repositories.BillRepository(bills);
        await billRepository.CreateAsync(bill, default);
        var billVersion = bill.RowVersion.ToArray();
        bills.ChangeTracker.Clear();
        var issuedBill = await billRepository.ChangeStatusAsync(bill.Id, B.BillStatus.Issued,
            billVersion, (_, _) => Task.CompletedTask, default);
        check(issuedBill!.BillNumber == "BILL-02-2026-000001" && issuedBill.VendorInvoiceNumber == "VENDOR-ORIGINAL-123",
            "Bills use the new internal number and preserve the vendor invoice reference.");

        var vendorCredit = new V.VendorCredit
        {
            RequestId = Guid.NewGuid(), VendorId = vendorId, VendorName = "Vendor", Branch = branch,
            Currency = "USD", CurrencyDecimalPlaces = 2, CreditDate = date, GrandTotal = 10,
            VendorCreditNoteNumber = "VENDOR-CREDIT-456"
        };
        var creditRepository = new VendorCreditService.API.Repositories.VendorCreditRepository(credits);
        await creditRepository.CreateAsync(vendorCredit, default);
        var vendorCreditVersion = vendorCredit.RowVersion.ToArray();
        credits.ChangeTracker.Clear();
        var issuedCredit = await creditRepository.ChangeStatusAsync(vendorCredit.Id, V.VendorCreditStatus.Issued,
            vendorCreditVersion, (_, _) => Task.CompletedTask, default);
        check(issuedCredit!.VendorCreditNumber == "VCN-02-2026-000001" && issuedCredit.VendorCreditNoteNumber == "VENDOR-CREDIT-456",
            "Vendor credits use the new number and preserve the vendor's credit note reference.");

        var paymentMade = new M.PaymentMade
        {
            RequestId = Guid.NewGuid(), BillId = bill.Id, BillNumber = issuedBill.BillNumber!,
            VendorId = vendorId, VendorName = "Vendor", Branch = branch, PaymentDate = date,
            Currency = "USD", CurrencyDecimalPlaces = 2, Amount = 20,
            PaymentModeId = await invoices.PaymentModes.Select(mode => mode.Id).SingleAsync(),
            PaymentMode = "Bank transfer"
        };
        var madeRepository = new PaymentMadeService.API.Repositories.PaymentMadeRepository(payments);
        var recorded = await madeRepository.RecordAsync(paymentMade, issuedBill.RowVersion, default);
        check(recorded.PaymentNumber == "PMT-02-2026-000001", "Recording a vendor payment saves the new format.");
        var retriedPayment = await madeRepository.RecordAsync(paymentMade, issuedBill.RowVersion, default);
        check(retriedPayment.Id == recorded.Id && retriedPayment.PaymentNumber == recorded.PaymentNumber,
            "Retrying a vendor payment does not allocate a second number.");

        var invoice = new SalesInvoice
        {
            ClientId = Guid.NewGuid(), ClientName = "Customer", Branch = branch, Currency = "USD",
            InvoiceNumber = "02-2026/012/987", InvoiceDate = date, DueDate = date.AddDays(7),
            Status = SalesInvoiceStatus.Issued, SubTotal = 1000, GrandTotal = 1000,
            Items = [new SalesInvoiceItem
            {
                LineNumber = 1, ServiceName = "Service", Unit = ServiceUnit.FixedFee,
                Quantity = 1, UnitPrice = 1000, LineSubTotal = 1000, LineTotal = 1000
            }]
        };
        invoices.SalesInvoices.Add(invoice);
        await invoices.SaveChangesAsync();
        var receivedRepository = new SalesInvoicePaymentRepository(invoices);
        var received = await receivedRepository.CreateAsync(new SalesInvoicePayment
        {
            SalesInvoiceId = invoice.Id, RequestId = Guid.NewGuid(), PaymentDate = date,
            Amount = 20, Currency = "USD", PaymentMode = "Bank transfer", Reference = "NUMBERING-CHECK"
        }, default);
        check(received.PaymentNumber == "PAY-02-2026-000001", "Recording a customer payment saves the new format, including on an old invoice.");
        var receivedService = new SalesInvoicePaymentService(new SalesInvoiceRepository(invoices), receivedRepository, null!, null!);
        var found = await receivedService.GetPagedAsync(1, 20, received.PaymentNumber, null, null, null, null, null, null, default);
        check(found.Total == 1 && found.Items[0].PaymentNumber == received.PaymentNumber,
            "New received payment numbers are returned and searchable without parsing them as database IDs.");
        var storedNumber = received.PaymentNumber;
        var branchRecord = await invoices.BranchMasters.SingleAsync(entry => entry.Name == branch);
        branchRecord.InvoiceNumberPrefix = "CHANGED";
        await invoices.SaveChangesAsync();
        var summary = await receivedService.GetSummaryAsync(invoice.Id, default);
        check(summary!.Payments.Single().PaymentNumber == storedNumber,
            "Saved receipt numbers remain unchanged after branch code settings change.");
        branchRecord.InvoiceNumberPrefix = "02";
        await invoices.SaveChangesAsync();

        var credit = new SalesCreditNote
        {
            RequestId = Guid.NewGuid(), SalesInvoiceId = invoice.Id, SalesInvoice = invoice,
            CreditNoteDate = date, Reason = "Numbering check",
            Items = [new SalesCreditNoteItem { SalesInvoiceItemId = invoice.Items.Single().Id, CreditAmount = 10 }]
        };
        var calculator = new SalesCreditNoteCalculator();
        calculator.Calculate(credit, invoice, [], 2);
        invoices.SalesCreditNotes.Add(credit);
        await invoices.SaveChangesAsync();
        var creditVersion = credit.RowVersion.ToArray();
        invoices.ChangeTracker.Clear();
        var customerCreditRepository = new SalesCreditNoteRepository(invoices, calculator);
        var issuedCustomerCredit = await customerCreditRepository.IssueAsync(credit.Id, creditVersion, default);
        check(issuedCustomerCredit!.CreditNoteNumber == "CDN-02-2026-000001", "Issuing a customer credit note saves the new format.");
        check(await invoices.SalesInvoices.Where(entry => entry.Id == invoice.Id).Select(entry => entry.InvoiceNumber).SingleAsync()
            == "02-2026/012/987", "Payments and credit notes preserve their original invoice number.");

        await using (var transaction = await invoices.Database.BeginTransactionAsync())
        {
            var tentative = await DocumentNumbering.NextAsync(invoices, "QTN", branch, date, default);
            check(tentative == "QTN-02-2026-000002", "Each document type has its own independent sequence.");
            await transaction.RollbackAsync();
        }
        await using (var transaction = await invoices.Database.BeginTransactionAsync())
        {
            var afterRollback = await DocumentNumbering.NextAsync(invoices, "QTN", branch, date, default);
            check(afterRollback == "QTN-02-2026-000002", "A failed transaction rolls back its number allocation.");
            await transaction.RollbackAsync();
        }
        await ExistingDocumentRenumberingChecks.RunAsync(connection, check);
    }
}
