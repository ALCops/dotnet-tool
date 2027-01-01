namespace ALCops.Fixtures.MicrosoftSymbols;

using Microsoft.Sales.Customer;

tableextension 50100 "Customer Ext" extends Customer
{
    fields
    {
        field(50100; "Encoded Name"; Text[250])
        {
            Caption = 'Encoded Name';
            DataClassification = CustomerContent;
        }
    }
}
