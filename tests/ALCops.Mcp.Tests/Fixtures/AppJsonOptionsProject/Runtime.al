codeunit 50104 "Ternary Operator"
{
    procedure Choose(Condition: Boolean): Integer
    begin
        exit(Condition ? 1 : 2);
    end;
}
