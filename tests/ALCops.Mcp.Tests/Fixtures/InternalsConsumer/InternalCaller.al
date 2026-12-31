codeunit 50100 "Internal Caller"
{
    procedure CallInternal(): Integer
    var
        ProviderMgt: Codeunit "Provider Mgt.";
    begin
        exit(ProviderMgt.GetInternalValue());
    end;
}
