namespace ALCops.Fixtures.MicrosoftSymbols;

using Microsoft.Sales.Customer;

pageextension 50100 "Customer Card Ext" extends "Customer Card"
{
    layout
    {
        addlast(General)
        {
            field("Encoded Name"; Rec."Encoded Name")
            {
                ApplicationArea = All;
            }
        }
    }

    actions
    {
        addlast(processing)
        {
            action(EncodeName)
            {
                ApplicationArea = All;
                Caption = 'Encode Name';

                trigger OnAction()
                var
                    CustomerNameMgt: Codeunit "Customer Name Mgt.";
                begin
                    CustomerNameMgt.EncodeName(Rec);
                end;
            }
        }
    }
}
