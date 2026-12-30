codeunit 50102 "Obsolete Caller"
{
    procedure CallObsolete()
    var
        ObsoleteCodeunit: Codeunit "Obsolete Codeunit";
    begin
        ObsoleteCodeunit.ObsoleteProcedure();
    end;
}

codeunit 50103 "Obsolete Codeunit"
{
    [Obsolete('Superseded.', '1.0')]
    procedure ObsoleteProcedure()
    begin
    end;
}
