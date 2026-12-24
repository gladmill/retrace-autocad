;; Retrace sample: a LISP command that runs UCS and then a SCRIPT file, which types DRAWCHAINDLG.
;; Same shape as a vendor add-in button whose LISP starts a script. Copy this file and chain.scr to C:/temp/retrace-chain/.
;; The "Chain..." button of the Retrace Samples tab (Dialogs panel) loads it when the drawing lacks C:CHAINADD, then runs it.
(defun C:CHAINADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/chain.scr")
  (princ)
)

;; DRAGADD: like CHAINADD, but its script (dragplace.scr) types DRAWCHAINDLG and then DRAWDRAGPLACE (a jig: insertion point, then rotation).
;; The "Drag place..." button of the Retrace Samples tab (Dialogs panel) runs it. Copy dragplace.scr to C:/temp/retrace-chain/ too.
(defun C:DRAGADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/dragplace.scr")
  (princ)
)

;; HIDDENADD: its script (hiddenmodal.scr) types DRAWHIDDENMODAL: a modal form nobody sees for 2 s, then the DRAWDRAGPLACE jig.
;; SLOWADD: its script (slowdialog.scr) types DRAWSLOWDIALOG: a real dialog that shows 0.8 s after AutoCAD entered its modal state.
(defun C:HIDDENADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/hiddenmodal.scr")
  (princ)
)
(defun C:SLOWADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/slowdialog.scr")
  (princ)
)

;; INSERTADD: its script (insertlist.scr) types DRAWINSERTLIST: the Insert list dialog (a tree, a list of large icons, Add / Quick add), then its prompts for a point and a rotation (a person's).
(defun C:INSERTADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/insertlist.scr")
  (princ)
)

;; INSERTTWOADD: its script (inserttwo.scr) types DRAWINSERTTWO: a dialog, "Insertion point:", a second dialog, "Rotation angle:" (a person's answers): a script chain with two dialogs.
(defun C:INSERTTWOADD ()
  (command "_.UCS" "_W")
  (command "_.SCRIPT" "C:/temp/retrace-chain/inserttwo.scr")
  (princ)
)

;; PICKLISP: the "Pick by LISP" button of the Marks Test tab (DRAWMARKSTAB). A LISP command that opens the DRAWPICK palette, for checking a palette that a LISP-run ribbon click opens.
(defun C:PICKLISP ()
  (command "_.DRAWPICK")
  (princ)
)

;; MAKELISP: the "Make by LISP" button of the Marks Test tab. A LISP command that makes a circle with a command and a line with entmake, for checking the result marks of a LISP run a ribbon click started.
(defun C:MAKELISP ()
  (command "_.CIRCLE" "30,30" "10")
  (entmakex (list '(0 . "LINE") '(8 . "0") (cons 10 (list 0.0 0.0 0.0)) (cons 11 (list 60.0 20.0 0.0))))
  (princ)
)
