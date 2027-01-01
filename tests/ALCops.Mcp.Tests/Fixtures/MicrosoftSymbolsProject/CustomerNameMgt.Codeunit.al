namespace ALCops.Fixtures.MicrosoftSymbols;

using Microsoft.Sales.Customer;
using System.Email;
using System.Reflection;
using System.Text;

codeunit 50100 "Customer Name Mgt."
{
    procedure EncodeName(var Customer: Record Customer)
    var
        Base64Convert: Codeunit "Base64 Convert";
        TypeHelper: Codeunit "Type Helper";
        CustomerName: Text;
    begin
        CustomerName := Customer.Name;
        Customer."Encoded Name" := CopyStr(Base64Convert.ToBase64(TypeHelper.UrlEncode(CustomerName)), 1, MaxStrLen(Customer."Encoded Name"));
        Customer."Home Page" := 'https://example.com';
        Customer.Modify(true);
    end;

    procedure GetOutstandingAmount(Customer: Record Customer): Decimal
    begin
        exit(Customer.GetShippedOutstandingInvoicesAmountLCY());
    end;

    procedure CreateMessage(Customer: Record Customer)
    var
        SMTPMessage: Codeunit "SMTP Message";
    begin
        SMTPMessage.AddFrom(Customer.Name, Customer."E-Mail");
        SMTPMessage.SetSubject(Customer.Name);
    end;
}
