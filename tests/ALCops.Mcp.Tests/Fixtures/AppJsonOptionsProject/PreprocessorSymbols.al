codeunit 50101 "Conditional Caller"
{
#if SPIKE_SYMBOL
    procedure CallObsolete()
    var
        ObsoleteCodeunit: Codeunit "Obsolete Codeunit";
    begin
        ObsoleteCodeunit.ObsoleteProcedure();
    end;
#endif
}
